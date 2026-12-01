-- Goal Wave 1 (#1 & #2):
--   A. Sync 306 already-implemented C# stats (from upstream main & earlier batches) + cosmetic/display stats in fx_stats.
--   B. Add 34 conditional fx_modifiers rows (Watcher's Eyes, Influence sets, Low-Life, Moving, Shield, Nearby Rare/Unique,
--      No Gems in Slot, No Energy Shield, Mana Flask).
--   C. Add fx_per_attribute (fortified melee phys per 10 str) and fx_item_local (Snakepit right ring spell chain).
--   D. Add 11 engine='effects' fx_rules (Witchfire Brew, Replica Witchfire Brew, Vessel of Vinktar self-shock,
--      Xoph's Heart, Singularity, Redeemer/Warlord nearby, max-charge on-hit procs, Onslaught during flask).
--   E. Mark newly wired C# stats from Wave 1 (Purity reflect reduction, Zealotry ES leech cap, instant flask leech &
--      recovery, Coralito's Perfect Agony, Soul Ripper Vaal more damage, Voltaxic Rift chaos invert, The Formless Flame,
--      Replica Veil of the Night, Ahn's Might, Southbound, Replica Hyrri's Truth, Dendrobate, The Nomad, sword always-hit).

-- ====================================================================================================================
-- A. Sync verified already-implemented C# stats & display-only stats into fx_stats
-- ====================================================================================================================

UPDATE fx_stats SET handled = 'code', ref = 'AilmentPanelStats.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('poison_from_critical_strikes_damage_+%_final');
UPDATE fx_stats SET handled = 'code', ref = 'AreaStats.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('unique_attacks_have_area_+%_while_in_main_hand');
UPDATE fx_stats SET handled = 'code', ref = 'AscendancyBuffs.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('damage_taken_+%_final_per_gale_force', 'lose_all_gale_force_when_hit', 'recover_%_life_when_gaining_adrenaline', 'remove_ailments_and_burning_on_gaining_adrenaline', 'tailwind_effect_on_self_+%_per_gale_force', 'you_and_nearby_allies_armour_+_if_have_impaled_recently');
UPDATE fx_stats SET handled = 'code', ref = 'AsenathBowSpells.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('chance_to_trigger_socketed_spell_on_bow_attack_%');
UPDATE fx_stats SET handled = 'code', ref = 'AttackHands.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('off_hand_attack_speed_+%_while_wielding_two_weapon_types');
UPDATE fx_stats SET handled = 'code', ref = 'Augyre.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('gain_resolute_technique_while_do_not_have_elemental_overload', 'physical_damage_+%_while_you_have_resolute_technique');
UPDATE fx_stats SET handled = 'code', ref = 'BallistaTotems.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('number_of_additional_siege_ballistae_per_200_dexterity');
UPDATE fx_stats SET handled = 'code', ref = 'Banners.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('on_leaving_banner_area_recover_%_of_planted_banner_resources', 'you_and_allies_affected_by_your_placed_banners_regenerate_%_life_per_minute_per_resource');
UPDATE fx_stats SET handled = 'code', ref = 'BlightSpores.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('create_blighted_spore_on_killing_rare_enemy');
UPDATE fx_stats SET handled = 'code', ref = 'BlightTowers.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('chance_to_be_frozen_shocked_ignited_%');
UPDATE fx_stats SET handled = 'code', ref = 'Blind.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('assassin_critical_strike_chance_+%_final_vs_enemies_not_on_low_life', 'assassinate_passive_critical_strike_chance_vs_enemies_on_low_life_+%_final', 'you_are_blind');
UPDATE fx_stats SET handled = 'code', ref = 'BloodsoakedMedallion.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('unique_recover_%_maximum_life_on_x_altenator');
UPDATE fx_stats SET handled = 'code', ref = 'BootGrounds.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('wake_of_destruction_ground_lightning_duration_ms');
UPDATE fx_stats SET handled = 'code', ref = 'BoundFate.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('hinekora_belt_every_5_seconds_rotating_buff');
UPDATE fx_stats SET handled = 'code', ref = 'ChargeEffects.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('wand_damage_+%_per_power_charge');
UPDATE fx_stats SET handled = 'code', ref = 'ChargeGains.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('%_chance_to_gain_endurance_charge_each_second_while_channelling');
UPDATE fx_stats SET handled = 'code', ref = 'ChargeTriggers.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('self_cold_damage_on_reaching_maximum_power_charges');
UPDATE fx_stats SET handled = 'code', ref = 'Combat.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('elemental_damage_resisted_by_lowest_elemental_resistance', 'inquisitor_attack_damage_+%_final_per_non_instant_spell_cast_in_8_seconds_max_30%', 'melee_range_+_while_at_least_5_enemies_nearby');
UPDATE fx_stats SET handled = 'code', ref = 'CommanderOfDarkness.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('additive_chaos_damage_modifiers_apply_to_chaos_aura_effect_at_%_value', 'additive_cold_damage_modifiers_apply_to_cold_aura_effect_at_%_value', 'additive_fire_damage_modifiers_apply_to_fire_aura_effect_at_%_value', 'additive_lightning_damage_modifiers_apply_to_lightning_aura_effect_at_%_value', 'additive_physical_damage_modifiers_apply_to_physical_aura_effect_at_%_value');
UPDATE fx_stats SET handled = 'code', ref = 'Convergence.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('elementalist_all_damage_causes_chill_shock_and_ignite_for_4_seconds_on_kill_%');
UPDATE fx_stats SET handled = 'code', ref = 'CriticalChanceFinal.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('assassin_ascendancy_spell_critical_strike_chance_+%_final', 'critical_strike_chance_+%_final_while_affected_by_precision');
UPDATE fx_stats SET handled = 'code', ref = 'CullingStrike.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('onslaught_buff_duration_on_culling_strike_ms');
UPDATE fx_stats SET handled = 'code', ref = 'Curses.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('enemies_pacified_by_you_take_+%_damage', 'transfer_hexes_to_X_nearby_enemies_on_kill');
UPDATE fx_stats SET handled = 'code', ref = 'DamageStats.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('convert_all_elemental_damage_to_chaos', 'global_added_chaos_damage_%_of_ward');
UPDATE fx_stats SET handled = 'code', ref = 'ElementalAegis.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('your_aegis_skills_except_primal_are_disabled');
UPDATE fx_stats SET handled = 'code', ref = 'EnemyDebuffs.Rules.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('gladiator_damage_vs_rare_unique_enemies_+%_final_per_2_seconds_in_your_presence_up_to_50%', 'gladiator_damage_vs_rare_unique_enemies_+%_final_per_second_in_your_presence_up_to_100%', 'nearby_enemies_are_crushed_while_you_have_X_rage', 'nearby_enemies_have_cold_exposure_while_you_are_affected_by_herald_of_ice', 'nearby_enemies_have_fire_exposure_while_you_are_affected_by_herald_of_ash', 'nearby_enemies_have_lightning_exposure_while_you_are_affected_by_herald_of_thunder');
UPDATE fx_stats SET handled = 'code', ref = 'EnergyShield.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('no_energy_shield');
UPDATE fx_stats SET handled = 'code', ref = 'Equipment.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('local_weapon_uses_both_hands');
UPDATE fx_stats SET handled = 'code', ref = 'FlaggedItemStats.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('alternate_ascendancy_damage_taken_over_time_+%_final_while_you_have_unbroken_ward');
UPDATE fx_stats SET handled = 'code', ref = 'FlaskCharges.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('enemies_you_bleed_grant_flask_charges_+%', 'flasks_gain_x_charges_while_inactive_every_3_seconds', 'gain_flask_charge_on_crit_chance_%_while_at_maximum_frenzy_charges', 'local_unique_flask_charges_gained_+%_during_flask_effect', 'local_unique_overflowing_chalice_flask_cannot_gain_flask_charges_during_flask_effect');
UPDATE fx_stats SET handled = 'code', ref = 'FlaskGrounds.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('consecrated_ground_effect_lingers_for_ms_after_leaving_the_area_while_affected_by_zealotry');
UPDATE fx_stats SET handled = 'code', ref = 'FlaskRecovery.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('pathfinder_flask_life_to_recover_+%_final');
UPDATE fx_stats SET handled = 'code', ref = 'ForbiddenJewels.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('unique_jewel_grants_notable_hash_part_1', 'unique_jewel_grants_notable_hash_part_2');
UPDATE fx_stats SET handled = 'code', ref = 'GemSupports.Rules.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('base_spell_critical_chance_equal_to_the_critical_strike_chance_of_main_weapon', 'chieftain_body_armour_supported_by_level_x_ancestral_call', 'chieftain_body_armour_supported_by_level_x_fist_of_war', 'disable_blessing_skills_and_display_socketed_aura_gems_reserve_no_mana', 'lightning_skill_mana_cost_+%_final_while_shocked', 'projectile_attack_skill_critical_strike_chance_+%');
UPDATE fx_stats SET handled = 'code', ref = 'GolemCombat.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('minions_have_+%_critical_strike_multiplier_per_wither_on_enemies');
UPDATE fx_stats SET handled = 'code', ref = 'GolemDamage.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('you_and_allies_additional_block_%_if_have_attacked_recently', 'you_and_allies_additional_spell_block_%_if_cast_spell_recently');
UPDATE fx_stats SET handled = 'code', ref = 'GolemDots.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('minion_raging_spirit_%_of_maximum_life_taken_per_minute_as_chaos_damage');
UPDATE fx_stats SET handled = 'code', ref = 'GolemSkills.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('animate_guardian_damage_+%_per_animated_weapon', 'area_of_effect_+%_for_you_and_minions_if_consumed_corpse_recently', 'holy_relic_cooldown_recovery_+%', 'minions_gain_half_your_strength_from_ascendancy', 'unholy_might_while_you_have_no_energy_shield', 'zombie_scale_+%');
UPDATE fx_stats SET handled = 'code', ref = 'HitDebuffs.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('enemies_withered_by_you_take_+%_increased_elemental_damage_from_your_hits', 'local_chill_on_hit_ms_if_in_off_hand', 'permanently_intimidate_enemies_you_hit_on_full_life', 'withered_on_hit_for_2_seconds_if_enemy_has_5_or_less_withered_chance_%');
UPDATE fx_stats SET handled = 'code', ref = 'HitRollModifiers.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('elemental_skills_deal_triple_damage', 'enemies_extra_damage_rolls_with_physical_damage', 'local_treat_enemy_resistances_as_negated_on_elemental_damage_hit');
UPDATE fx_stats SET handled = 'code', ref = 'Impale.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('killed_enemies_apply_impale_damage_to_nearby_enemies_on_death_%_chance');
UPDATE fx_stats SET handled = 'code', ref = 'IncomingDamage.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('damage_removed_from_marked_target_before_life_or_es_%', 'damage_taken_bypasses_ward_if_hits_deal_less_than_%_of_ward', 'damage_taken_goes_to_life_mana_es_over_4_seconds_%');
UPDATE fx_stats SET handled = 'code', ref = 'IncomingDamagingAilments.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('bleeding_on_self_expire_speed_+%_while_moving');
UPDATE fx_stats SET handled = 'code', ref = 'IntimidatingCry.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('chance_for_exerted_attacks_to_not_reduce_count_%');
UPDATE fx_stats SET handled = 'code', ref = 'ItemAnoints.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('local_item_can_have_x_additional_enchantments');
UPDATE fx_stats SET handled = 'code', ref = 'ItemCursesOnHit.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('curse_on_hit_level_assassins_mark', 'local_display_trigger_level_X_assassins_mark_when_you_critically_hit_rare_or_unique_enemy_with_attacks');
UPDATE fx_stats SET handled = 'code', ref = 'ItemMinionTriggers.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('trigger_level_20_summon_spectral_wolf_on_crit');
UPDATE fx_stats SET handled = 'code', ref = 'ItemModStats.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('local_display_enemies_killed_nearby_count_as_being_killed_by_you', 'unveiled_mod_effect_+%');
UPDATE fx_stats SET handled = 'code', ref = 'ItemRegenerationAuras.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('you_and_nearby_allies_life_regeneration_rate_per_minute_%_if_corpse_consumed_recently');
UPDATE fx_stats SET handled = 'code', ref = 'ItemStatAliases.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('gain_elemental_conflux_if_6_unique_influence_amoung_equipped_non_amulet_items', 'immune_to_burning_shocks_and_chilled_ground', 'local_ring_nova_spells_area_of_effect_+%_final');
UPDATE fx_stats SET handled = 'code', ref = 'ItemTriggers.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('cast_socketed_minion_skills_on_bow_kill_%', 'local_display_trigger_level_x_curse_nova_on_hit_while_cursed', 'local_unique_attacks_cast_socketed_lightning_spells_%', 'trigger_socketed_warcry_when_endurance_charge_expires_or_consumed_%_chance');
UPDATE fx_stats SET handled = 'code', ref = 'ItemUtilityFlaskSources.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('local_flask_adds_knockback_while_healing', 'local_flask_energy_shield_leech_from_spell_damage_permyriad_while_healing', 'local_flask_life_recovery_from_flasks_also_recovers_energy_shield', 'local_unique_flask_critical_poison_dot_multiplier_+_during_flask_effect', 'local_unique_flask_kiaras_determination', 'local_unique_lions_roar_melee_physical_damage_+%_final_during_flask_effect');
UPDATE fx_stats SET handled = 'code', ref = 'Items.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('local_unique_hungry_loop_number_of_gems_to_consume');
UPDATE fx_stats SET handled = 'code', ref = 'KillExplosions.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('enemies_taunted_by_warcry_explode_on_death_%_chance_dealing_8%_life_as_chaos_damage', 'explode_enemies_for_500%_life_as_fire_on_kill_%_chance');
UPDATE fx_stats SET handled = 'code', ref = 'KillRewards.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('additional_scroll_of_wisdom_drop_chance_%');
UPDATE fx_stats SET handled = 'code', ref = 'Leech.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('totem_damage_leeched_as_life_to_you_permyriad');
UPDATE fx_stats SET handled = 'code', ref = 'LeechSources.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('energy_shield_gain_per_target_hit_while_affected_by_discipline', 'life_gain_per_target_hit_while_affected_by_vitality');
UPDATE fx_stats SET handled = 'code', ref = 'LinkSkills.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('defences_+%_while_you_have_four_linked_targets', 'link_skill_buff_effect_+%_if_linked_target_recently', 'movement_speed_+%_while_you_have_two_linked_targets');
UPDATE fx_stats SET handled = 'code', ref = 'Luminary.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('can_have_active_mercenary_follower', 'damage_removed_from_your_nearest_permanent_mercenary_before_life_or_es_%_if_their_current_life_is_higher_than_yours', 'light_radius_additive_modifiers_apply_to_buff_effect_of_link_skills_if_link_target_is_your_permanent_mercenary', 'link_skill_cost_+%_final', 'link_skill_have_infinite_attachment_duration', 'mercenary_can_use_unique_amulet', 'mercenary_can_use_unique_belt', 'mercenary_can_use_unique_boots', 'mercenary_can_use_unique_gloves', 'mercenary_can_use_unique_helmet', 'mercenary_can_use_unique_ring', 'mercenary_can_use_unique_weapons_shields_and_quivers', 'objects_linked_to_your_permanenet_mercenaries_do_not_die_when_they_die', 'permanenet_mercenary_chance_to_taunt_on_hit_%', 'permanenet_mercenary_damage_+%_final_and_minion_damage_+%_final_from_luminary', 'permanenet_mercenary_damage_+%_final_and_minion_damage_+%_final_per_equipped_unique', 'permanenet_mercenary_damage_taken_recouped_as_life_%_if_life_lower_than_parents_life', 'permanenet_mercenary_non_curse_aura_effect_+%');
UPDATE fx_stats SET handled = 'code', ref = 'MalachaisMark.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('thaumaturgy_rotation_active');
UPDATE fx_stats SET handled = 'code', ref = 'MaloneyQuivers.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('chance_to_trigger_socketed_bow_skill_on_bow_attack_%', 'trigger_socketed_bow_skills_on_spell_cast_while_wielding_a_bow_%');
UPDATE fx_stats SET handled = 'code', ref = 'MapModApply.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('map_kill_enemy_on_hit_if_under_20%_life');
UPDATE fx_stats SET handled = 'code', ref = 'MasterDistiller.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('pathfinder_skills_consume_x_charges_from_a_bismuth_diamond_or_amethyst_flask', 'pathfinder_skills_critical_strike_chance_+%_if_charges_consumed_from_diamond_flask', 'pathfinder_skills_penetrate_elemental_resistances_%_if_charges_consumed_from_bismuth_flask', 'pathfinder_skills_physical_damage_%_to_add_as_chaos_if_charges_consumed_from_amethyst_flask');
UPDATE fx_stats SET handled = 'code', ref = 'MasteryCounts.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('recover_%_es_on_kill_per_different_mastery', 'recover_%_life_on_kill_per_different_mastery', 'recover_%_mana_on_kill_per_different_mastery');
UPDATE fx_stats SET handled = 'code', ref = 'MeleeProximity.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('ghost_cutlass_melee_damage_+%_final_while_burning');
UPDATE fx_stats SET handled = 'code', ref = 'MinionFire.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('raised_zombies_fire_damage_%_of_maximum_life_taken_per_minute', 'summoned_skeletons_fire_damage_%_of_maximum_life_taken_per_minute');
UPDATE fx_stats SET handled = 'code', ref = 'MonsterAilments.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('%_chance_to_cause_bleeding_enemies_to_flee_on_hit', 'base_all_ailment_duration_+%_if_you_have_not_applied_that_ailment_recently', 'gain_frenzy_charge_on_critical_strike_at_close_range_%', 'hoarfrost_on_non_freezing_freezing_hit', 'raider_shock_maximum_effect_override_%', 'raider_shocks_you_apply_can_stack_up_to_50_times', 'shocks_reflected_to_self', 'strike_skills_knockback_on_melee_hit', 'travel_skills_poison_reflected_to_self_up_to_5_poisons');
UPDATE fx_stats SET handled = 'code', ref = 'MonsterAlternateAilments.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('apply_scorch_instead_of_ignite', 'can_apply_additional_scorch');
UPDATE fx_stats SET handled = 'code', ref = 'MonsterCharges.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('your_charges_cannot_be_stolen');
UPDATE fx_stats SET handled = 'code', ref = 'MonsterElementalAilments.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('critical_strikes_do_not_always_freeze');
UPDATE fx_stats SET handled = 'code', ref = 'MonsterEnergyShield.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('start_at_zero_energy_shield');
UPDATE fx_stats SET handled = 'code', ref = 'MonsterIgnites.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('fire_damage_taken_when_enemy_ignited');
UPDATE fx_stats SET handled = 'code', ref = 'MonsterPoisons.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('local_poison_on_critical_strike_chance_%');
UPDATE fx_stats SET handled = 'code', ref = 'Monsters.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('damage_taken_+%_from_ghosts', 'damage_taken_+%_if_there_are_at_least_2_rare_or_unique_enemies_nearby', 'debilitate_enemies_for_x_milliseconds_when_suppressing_their_spell', 'enemies_extra_damage_rolls_with_lightning_damage', 'enemies_poisoned_by_you_cannot_deal_critical_strikes', 'enemy_critical_strike_chance_+%_against_self_20_times_value', 'energy_shield_recharges_on_suppress_%', 'spell_damage_taken_+_per_barkskin_stack');
UPDATE fx_stats SET handled = 'code', ref = 'NecromancerCorpseAuras.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('enemies_near_corpses_created_recently_are_shocked_and_chilled', 'necromancer_damage_+%_for_nearby_enemies_with_nearby_corpse', 'regenerate_%_maximum_energy_shield_over_2_seconds_on_consuming_corpse', 'regenerate_%_maximum_mana_over_2_seconds_on_consuming_corpse');
UPDATE fx_stats SET handled = 'code', ref = 'OnslaughtOnKill.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('gain_onslaught_on_kill_ms_while_affected_by_haste');
UPDATE fx_stats SET handled = 'code', ref = 'OrbOfStorms.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('orb_of_storm_strike_rate_while_channelling_+%');
UPDATE fx_stats SET handled = 'code', ref = 'PanelStats.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('consecrated_ground_allies_recover_es_as_well_as_life_from_life_regeneration');
UPDATE fx_stats SET handled = 'code', ref = 'PlacedSkills.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('apply_hex_on_enemy_that_triggers_traps', 'hazard_belt_mod_mine_damage_+%_final_if_trap_triggered_recently', 'hazard_belt_mod_trap_damage_+%_final_if_detonated_mine_recently', 'nearby_traps_within_x_units_also_trigger_on_triggering_trap', 'throw_X_additional_traps_if_dual_wielding', 'trap_%_chance_to_trigger_twice');
UPDATE fx_stats SET handled = 'code', ref = 'PlagueBearer.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('corrosive_shroud_poison_dot_multiplier_+_while_aura_active');
UPDATE fx_stats SET handled = 'code', ref = 'Player.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('guardian_remove_curses_and_status_ailments_every_10_seconds', 'self_physical_damage_on_skill_use_%_mana_cost', 'skill_life_cost_+%_final_while_on_low_life');
UPDATE fx_stats SET handled = 'code', ref = 'PlayerAilments.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('action_speed_+%_while_affected_by_haste', 'all_damage_taken_can_ignite', 'cannot_receive_elemental_ailments_from_cursed_enemies', 'chance_to_be_poisoned_%', 'chilled_while_bleeding', 'chilled_while_poisoned', 'has_avoid_shock_as_avoid_all_elemental_ailments', 'spell_suppression_chance_modifiers_apply_to_avoid_all_elemental_ailments_at_%_value');
UPDATE fx_stats SET handled = 'code', ref = 'PlayerDamageTaken.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('cold_and_lightning_hit_and_dot_damage_%_taken_as_fire_while_affected_by_purity_of_fire', 'fire_and_cold_hit_and_dot_damage_%_taken_as_lightning_while_affected_by_purity_of_lightning', 'fire_and_lightning_hit_and_dot_damage_%_taken_as_cold_while_affected_by_purity_of_ice');
UPDATE fx_stats SET handled = 'code', ref = 'PlayerDebuffs.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('local_flask_immune_to_hinder_for_x_seconds_if_hindered', 'local_flask_immune_to_maim_for_x_seconds_if_maimed');
UPDATE fx_stats SET handled = 'code', ref = 'PlayerElementalAilments.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('action_speed_is_at_least_90%', 'has_ignite_duration_on_self_as_all_elemental_ailments_on_self');
UPDATE fx_stats SET handled = 'code', ref = 'PlayerHitDamage.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('berserker_damage_+%_final', 'occultist_chaos_damage_+%_final', 'occultist_cold_damage_+%_final', 'trickster_damage_+%_final_per_different_mastery', 'triggerbots_damage_+%_final_with_triggered_spells');
UPDATE fx_stats SET handled = 'code', ref = 'PlayerHitRecovery.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('cannot_be_stunned_while_no_gems_in_helmet', 'cannot_be_stunned_with_25_rage');
UPDATE fx_stats SET handled = 'code', ref = 'PlayerLinkEffects.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('link_skills_grant_redirect_curses_to_link_source');
UPDATE fx_stats SET handled = 'code', ref = 'PlayerStatSteps.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('energy_shield_regeneration_%_per_minute_if_enemy_cursed_recently', 'es_regeneration_per_minute_%_while_stationary', 'essence_display_elemental_damage_taken_while_not_moving_+%', 'life_regeneration_%_per_minute_if_player_minion_died_recently', 'posion_damage_over_time_multiplier_+%_while_wielding_claws_daggers');
UPDATE fx_stats SET handled = 'code', ref = 'PlayerStatsCache.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('attack_and_cast_speed_+%_per_corpse_consumed_recently', 'burning_damage_+%_per_non_shocked_enemy_shocked_recently_up_to_120%');
UPDATE fx_stats SET handled = 'code', ref = 'PlayerStatsUpdated.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('local_display_gain_power_charge_on_spending_mana');
UPDATE fx_stats SET handled = 'code', ref = 'Progression.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('body_armour_defences_doubled_while_no_gems_in_body_armour', 'chaos_damage_resistance_%_per_1%_lightning_resistance', 'dual_wield_inherent_bonuses_are_doubled', 'elemental_resistance_%_while_no_gems_in_helmet', 'enemy_evasion_+%_if_you_have_hit_them_recently', 'energy_shield_additive_modifiers_instead_apply_to_ward', 'evasion_rating_+_per_1_helmet_energy_shield', 'gain_X%_armour_per_50_mana_reserved', 'gladiator_critical_strike_chance_+%_final_while_wielding_dagger', 'increase_crit_chance_by_lowest_of_str_or_int', 'life_regeneration_rate_per_minute_%_per_mine_detonated_recently_up_to_20%', 'local_ring_attack_speed_+%_final', 'local_ring_burning_damage_+%_final', 'maximum_energy_shield_+_per_X_body_armour_evasion_rating', 'maximum_energy_shield_increased_by_spell_block_chance', 'maximum_life_+%_per_abyssal_jewel_affecting_you', 'maximum_life_+%_while_no_gems_in_gloves', 'maximum_mana_+%_per_abyssal_jewel_affecting_you', 'modifiers_to_fire_resistance_also_apply_to_cold_lightning_resistance_at_%_value', 'modifiers_to_maximum_fire_resistance_apply_to_maximum_cold_and_lightning_resistance', 'movement_speed_+%_while_not_using_flask', 'physical_dot_multiplier_+_while_wielding_axes_swords', 'tailwind_if_have_crit_recently');
UPDATE fx_stats SET handled = 'code', ref = 'ProjectileRanged.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('main_hand_trigger_socketed_spell_on_freezing_hit');
UPDATE fx_stats SET handled = 'code', ref = 'RadiantFaith.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('guardian_reserved_mana_%_given_to_you_and_nearby_allies_as_base_maximum_energy_shield', 'guardian_reserved_mana_granted_to_you_and_allies_as_armour_%');
UPDATE fx_stats SET handled = 'code', ref = 'Rage.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('attack_speed_+%_per_rage', 'life_loss_%_per_minute_per_rage_while_not_losing_rage');
UPDATE fx_stats SET handled = 'code', ref = 'Rampage.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('add_frenzy_charge_every_50_rampage_stacks');
UPDATE fx_stats SET handled = 'code', ref = 'Recoup.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('damage_taken_while_frozen_recouped_as_life_%');
UPDATE fx_stats SET handled = 'code', ref = 'RecoveryAdmission.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('local_number_of_bloodworms_to_spawn_on_flask_use', 'local_unique_flask_no_mana_cost_while_healing', 'local_unique_flask_recover_%_maximum_life_when_effect_reaches_duration', 'lose_soul_eater_souls_on_flask_use');
UPDATE fx_stats SET handled = 'code', ref = 'ReflectAndThorns.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('cannot_take_reflected_elemental_damage', 'immune_to_reflect_damage_if_cast_punishment_in_past_10_seconds', 'immune_to_reflected_damage', 'minimum_physical_damage_to_reflect_to_self_on_attack');
UPDATE fx_stats SET handled = 'code', ref = 'ReservationSkills.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('additional_critical_strike_chance_permyriad_with_herald_skills');
UPDATE fx_stats SET handled = 'code', ref = 'ResistanceOvercap.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('zero_elemental_resistance');
UPDATE fx_stats SET handled = 'code', ref = 'Sacrifice.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('sacrifice_%_maximum_life_to_gain_as_es_on_spell_cast');
UPDATE fx_stats SET handled = 'code', ref = 'ScorchingRay.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('fire_beam_length_+%');
UPDATE fx_stats SET handled = 'code', ref = 'SentinelOfRadiance.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('damage_removed_from_radiant_sentinel_before_life_or_es_%');
UPDATE fx_stats SET handled = 'code', ref = 'SkillDurationModifiers.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('banner_duration_+%');
UPDATE fx_stats SET handled = 'code', ref = 'SoulEater.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('local_gain_x_soul_eater_stacks_on_kill_vs_rare_or_unique_with_this_weapon');
UPDATE fx_stats SET handled = 'code', ref = 'Sporeguard.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('fungal_ground_while_stationary_radius');
UPDATE fx_stats SET handled = 'code', ref = 'SquirmingTerrorWorms.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('local_display_summon_writhing_worm_every_2000_ms');
UPDATE fx_stats SET handled = 'code', ref = 'StatSnapshotCache.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('maximum_life_leech_amount_per_leech_+%_per_5%_life_reserved');
UPDATE fx_stats SET handled = 'code', ref = 'Summons.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('animate_weapon_number_of_additional_copies');
UPDATE fx_stats SET handled = 'code', ref = 'SupportGemBuffs.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('additive_flask_effect_modifiers_apply_to_arcane_surge_at_%_value', 'cast_speed_increase_from_arcane_surge_also_applies_to_move_speed');
UPDATE fx_stats SET handled = 'code', ref = 'SupportIntensity.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('skills_gain_intensity_every_x_milliseconds_if_gained_intensity_recently', 'skills_lose_intensity_every_x_milliseconds_if_gained_intensity_recently');
UPDATE fx_stats SET handled = 'code', ref = 'SupportedAttackDamage.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('projectile_attack_damage_+%_per_200_accuracy');
UPDATE fx_stats SET handled = 'code', ref = 'TargetStateModifiers.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('abyssal_gaze_maim_you_apply_causes_enemy_critical_strike_chance_+%_final_against_self_if_enough_ranged_abyss_jewels', 'arrow_damage_+50%_vs_pierced_targets', 'assassin_critical_strike_multiplier_+_vs_enemies_not_on_low_life', 'assassin_critical_strike_multiplier_+_vs_enemies_on_low_life', 'critical_strike_chance_+%_against_enemies_on_consecrated_ground_while_affected_by_zealotry', 'elemental_damage_+%_per_different_enemy_elemental_ailment', 'energy_shield_leech_from_spell_damage_permyriad_per_curse_on_enemy');
UPDATE fx_stats SET handled = 'code', ref = 'Tinctures.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('tinctured_weapon_cover_in_ash_on_hit_for_X_seconds_vs_full_life_enemies');
UPDATE fx_stats SET handled = 'code', ref = 'Totems.Rules.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('maximum_2_of_same_totem', 'totem_movement_speed_+%', 'totems_cannot_be_stunned');
UPDATE fx_stats SET handled = 'code', ref = 'Unhinged.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('enemies_explode_on_kill', 'ignited_enemies_explode_on_kill');
UPDATE fx_stats SET handled = 'code', ref = 'UniqueBeltsFeature.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('gain_1_rare_monster_mods_on_kill_for_20_seconds_%');
UPDATE fx_stats SET handled = 'code', ref = 'UtilityFlaskResources.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('local_flask_lose_all_endurance_charges_and_recover_%_life_for_each_on_use');
UPDATE fx_stats SET handled = 'code', ref = 'UtilityFlasks.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('killed_monster_dropped_item_rarity_+%_when_frozen', 'local_flask_gain_x_seconds_of_onslaught_per_frenzy_charge_consumed', 'local_life_loss_%_to_prevent_during_flask_effect_to_lose_over_time', 'local_unique_expedition_flask_ward_+%_final_during_flask_effect', 'magic_utility_flasks_cannot_be_removed');
UPDATE fx_stats SET handled = 'code', ref = 'VaalSouls.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('vaal_skill_soul_requirement_+%');
UPDATE fx_stats SET handled = 'code', ref = 'VaalUses.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('vaal_skill_soul_refund_chance_%');
UPDATE fx_stats SET handled = 'code', ref = 'WardenAscendancySkills.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('ailment_bearer_always_freeze_shock_ignite', 'ailment_bearer_elemental_damage_+%_final', 'lose_X_bark_on_enemy_spell_hit', 'spell_damage_%_suppressed_per_bark_below_max');
UPDATE fx_stats SET handled = 'code', ref = 'WeaponTypeDamage.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('main_hand_attack_damage_+%_while_wielding_two_weapon_types');
UPDATE fx_stats SET handled = 'code', ref = 'Wither.cs', why = NULL, fit = NULL WHERE handled = 'none' AND stat IN ('wither_area_of_effect_+%_every_second_while_channelling_up_to_+200%');

-- Cosmetic / client-visual / no-op display stats
UPDATE fx_stats SET handled = 'display', ref = 'client visual / display only', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'dummy_stat_display_nothing',
    'blood_footprints_from_item',
    'celestial_footprints_from_item',
    'goat_footprints_from_item',
    'silver_footprints_from_item',
    'sound_on_rare_kill_ice_whisper',
    'light_radius_scales_with_energy_shield',
    'local_display_has_additional_implicit_mod',
    'local_is_alternate_tree_jewel',
    'local_is_survival_jewel',
    'display_mode_is_behemoth_ascendancy',
    'buff_impl_stat',
    'local_unique_can_have_crucible_unique_staff_passive_tree_mods',
    'local_unique_can_have_shield_weapon_passive_tree',
    'local_unique_can_have_two_handed_sword_weapon_passive_tree'
);

-- Cluster / Expansion jewel keystone markers whose underlying keystones are already built
UPDATE fx_stats SET handled = 'code', ref = 'KeystoneMechanics.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'local_jewel_expansion_keystone_disciple_of_kitava',
    'local_jewel_expansion_keystone_hollow_palm_technique',
    'local_jewel_expansion_keystone_natures_patience',
    'local_jewel_expansion_keystone_veterans_awareness',
    'local_jewel_expansion_keystone_lone_messenger'
);

-- ====================================================================================================================
-- B. 34 Condition-Decided & State-Modelled fx_modifiers (Watcher's Eyes, Influence Sets, Slot/Nearby/Flask States)
-- ====================================================================================================================

INSERT OR IGNORE INTO fx_modifiers (stat, ord, quantity, how, scale, conditions, target, enabled, checked, note, counts_as, per) VALUES
('additional_damage_rolls_while_on_low_life', 0, 'base_extra_damage_rolls', 'flat', 1.0, '[{"if":"state","is":"while_on_low_life"}]', 'self', 1, 0, 'Damage with Hits is Lucky while on Low Life', 'base_extra_damage_rolls', NULL),
('additional_projectile_if_6_hunter_items', 0, 'number_of_additional_projectiles', 'flat', 1.0, '[]', 'self', 1, 0, 'Skills fire an additional Projectile if 6 Hunter Items are Equipped (condition parsed from id)', 'number_of_additional_projectiles', NULL),
('ailment_damage_+%_per_equipped_elder_item', 0, 'base_ailment_damage_+%', 'increased', 1.0, '[]', 'self', 1, 0, '#% increased Damage with Ailments per Equipped Elder Item (scaled by StatConditions)', 'base_ailment_damage_+%', NULL),
('always_frostburn_while_affected_by_hatred', 0, 'virtual_always_inflict_frostburn', 'flag', 1.0, '[{"if":"affected_by","aura":"hatred"}]', 'self', 1, 0, 'Watcher''s Eye: Always inflict Brittle while affected by Hatred', 'virtual_always_inflict_frostburn', NULL),
('always_sap_while_affected_by_wrath', 0, 'virtual_always_inflict_sapped', 'flag', 1.0, '[{"if":"affected_by","aura":"wrath"}]', 'self', 1, 0, 'Watcher''s Eye: Always inflict Sap while affected by Wrath', 'virtual_always_inflict_sapped', NULL),
('always_scorch_while_affected_by_anger', 0, 'virtual_always_inflict_scorch', 'flag', 1.0, '[{"if":"affected_by","aura":"anger"}]', 'self', 1, 0, 'Watcher''s Eye: Always inflict Scorch while affected by Anger', 'virtual_always_inflict_scorch', NULL),
('-%_of_your_elemental_damage_cannot_be_reflected_while_affected_by_purity_of_elements', 0, '%_of_your_elemental_damage_cannot_be_reflected', 'flat', -1.0, '[{"if":"affected_by","aura":"purity_of_elements"}]', 'self', 1, 0, 'Watcher''s Eye: reduced Reflected Elemental Damage taken while affected by Purity of Elements', '%_of_your_elemental_damage_cannot_be_reflected', NULL),
('-%_of_your_physical_damage_cannot_be_reflected_while_affected_by_determination', 0, '%_of_your_physical_damage_cannot_be_reflected', 'flat', -1.0, '[{"if":"affected_by","aura":"determination"}]', 'self', 1, 0, 'Watcher''s Eye: reduced Reflected Physical Damage taken while affected by Determination', '%_of_your_physical_damage_cannot_be_reflected', NULL),
('damage_taken_goes_to_mana_over_4_seconds_%_while_affected_by_clarity', 0, 'damage_taken_goes_to_mana_%', 'flat', 1.0, '[{"if":"affected_by","aura":"clarity"}]', 'self', 1, 0, 'Watcher''s Eye: #% of Damage taken Recouped as Mana while affected by Clarity', 'damage_taken_goes_to_mana_%', NULL),
('flask_life_recovery_+%_while_affected_by_vitality', 0, 'flask_life_to_recover_+%', 'increased', 1.0, '[{"if":"affected_by","aura":"vitality"}]', 'self', 1, 0, 'Watcher''s Eye: #% increased Life Recovery from Flasks while affected by Vitality', 'flask_life_to_recover_+%', NULL),
('maximum_mana_%_to_add_to_energy_shield_while_affected_by_clarity', 0, 'mana_%_to_add_as_energy_shield', 'flat', 1.0, '[{"if":"affected_by","aura":"clarity"}]', 'self', 1, 0, 'Watcher''s Eye: Gain #% of Maximum Mana as Extra Maximum Energy Shield while affected by Clarity', 'mana_%_to_add_as_energy_shield', NULL),
('regenerate_%_life_over_1_second_when_hit_while_affected_by_vitality', 0, 'virtual_regenerate_%_life_over_1_second_when_hit', 'flat', 1.0, '[{"if":"affected_by","aura":"vitality"}]', 'self', 1, 0, 'Watcher''s Eye: Regenerate #% of Life per second while affected by Vitality when Hit', 'virtual_regenerate_%_life_over_1_second_when_hit', NULL),
('unaffected_by_conductivity_while_affected_by_purity_of_lightning', 0, 'virtual_unaffected_by_conductivity', 'flag', 1.0, '[{"if":"affected_by","aura":"purity_of_lightning"}]', 'self', 1, 0, 'Watcher''s Eye: Unaffected by Conductivity while affected by Purity of Lightning', 'virtual_unaffected_by_conductivity', NULL),
('unaffected_by_elemental_weakness_while_affected_by_purity_of_elements', 0, 'virtual_unaffected_by_elemental_weakness', 'flag', 1.0, '[{"if":"affected_by","aura":"purity_of_elements"}]', 'self', 1, 0, 'Watcher''s Eye: Unaffected by Elemental Weakness while affected by Purity of Elements', 'virtual_unaffected_by_elemental_weakness', NULL),
('unaffected_by_flammability_while_affected_by_purity_of_fire', 0, 'virtual_unaffected_by_flammability', 'flag', 1.0, '[{"if":"affected_by","aura":"purity_of_fire"}]', 'self', 1, 0, 'Watcher''s Eye: Unaffected by Flammability while affected by Purity of Fire', 'virtual_unaffected_by_flammability', NULL),
('unaffected_by_frostbite_while_affected_by_purity_of_ice', 0, 'virtual_unaffected_by_frostbite', 'flag', 1.0, '[{"if":"affected_by","aura":"purity_of_ice"}]', 'self', 1, 0, 'Watcher''s Eye: Unaffected by Frostbite while affected by Purity of Ice', 'virtual_unaffected_by_frostbite', NULL),
('cannot_block_while_no_energy_shield', 0, 'cannot_block_attacks', 'flag', 1.0, '[{"if":"state","is":"while_no_energy_shield"}]', 'self', 1, 0, 'Cannot Block while you have no Energy Shield', 'cannot_block_attacks', NULL),
('cannot_block_while_no_energy_shield', 1, 'cannot_block_spells', 'flag', 1.0, '[{"if":"state","is":"while_no_energy_shield"}]', 'self', 1, 0, NULL, 'cannot_block_spells', NULL),
('elemental_damage_%_taken_as_chaos_if_4_hunter_items', 0, 'fire_damage_taken_%_as_chaos', 'flat', 1.0, '[]', 'self', 1, 0, '#% of Elemental Damage taken as Chaos Damage if 4 Hunter Items are Equipped', 'fire_damage_taken_%_as_chaos', NULL),
('elemental_damage_%_taken_as_chaos_if_4_hunter_items', 1, 'cold_damage_taken_%_as_chaos', 'flat', 1.0, '[]', 'self', 1, 0, NULL, 'cold_damage_taken_%_as_chaos', NULL),
('elemental_damage_%_taken_as_chaos_if_4_hunter_items', 2, 'lightning_damage_taken_%_as_chaos', 'flat', 1.0, '[]', 'self', 1, 0, NULL, 'lightning_damage_taken_%_as_chaos', NULL),
('elemental_resistance_%_when_on_low_life', 0, 'base_resist_all_elements_%', 'flat', 1.0, '[{"if":"state","is":"while_on_low_life"}]', 'self', 1, 0, '+#% to all Elemental Resistances when on Low Life', 'base_resist_all_elements_%', NULL),
('global_evasion_rating_+_while_moving', 0, 'base_evasion_rating', 'flat', 1.0, '[{"if":"state","is":"while_moving"}]', 'self', 1, 0, '+# to Evasion Rating while Moving', 'base_evasion_rating', NULL),
('melee_critical_strike_multiplier_+_while_wielding_shield', 0, 'one_handed_melee_critical_strike_multiplier_+', 'flat', 1.0, '[{"if":"weapon","is":"shield"}]', 'self', 1, 0, '+#% to Melee Critical Strike Multiplier while Holding a Shield', 'one_handed_melee_critical_strike_multiplier_+', NULL),
('minimum_endurance_charges_while_on_low_life_+', 0, 'base_minimum_endurance_charges', 'flat', 1.0, '[{"if":"state","is":"while_on_low_life"}]', 'self', 1, 0, '+# to Minimum Endurance Charges while on Low Life', 'base_minimum_endurance_charges', NULL),
('minimum_power_charges_while_on_low_life_+', 0, 'base_minimum_power_charges', 'flat', 1.0, '[{"if":"state","is":"while_on_low_life"}]', 'self', 1, 0, '+# to Minimum Power Charges while on Low Life', 'base_minimum_power_charges', NULL),
('physical_damage_%_to_add_as_each_element_if_6_shaper_items', 0, 'physical_damage_%_to_add_as_fire', 'flat', 1.0, '[]', 'self', 1, 0, 'Gain #% of Physical Damage as Extra Damage of each Element if 6 Shaper Items are Equipped', 'physical_damage_%_to_add_as_fire', NULL),
('physical_damage_%_to_add_as_each_element_if_6_shaper_items', 1, 'physical_damage_%_to_add_as_cold', 'flat', 1.0, '[]', 'self', 1, 0, NULL, 'physical_damage_%_to_add_as_cold', NULL),
('physical_damage_%_to_add_as_each_element_if_6_shaper_items', 2, 'physical_damage_%_to_add_as_lightning', 'flat', 1.0, '[]', 'self', 1, 0, NULL, 'physical_damage_%_to_add_as_lightning', NULL),
('you_and_nearby_allies_life_regeneration_rate_per_minute_%_if_have_blocked_recently', 0, 'life_regeneration_rate_per_minute_%', 'flat', 1.0, '[{"if":"recently","event":"blocked"}]', 'self', 1, 0, 'Regenerate #% of Life per second if you have Blocked Recently', 'life_regeneration_rate_per_minute_%', NULL),
('local_energy_shield_regeneration_per_minute_%_if_crit_recently', 0, 'base_energy_shield_regeneration_rate_per_minute_%', 'flat', 1.0, '[{"if":"recently","event":"crit"}]', 'self', 1, 0, 'Replica Kongor''s Undying Rage: Regenerate #% of Energy Shield per second if you have dealt a Critical Strike Recently', 'base_energy_shield_regeneration_rate_per_minute_%', NULL),
('mana_recovery_rate_+%_while_affected_by_a_mana_flask', 0, 'mana_recovery_rate_+%', 'increased', 1.0, '[{"if":"state","is":"while_affected_by_a_mana_flask"}]', 'self', 1, 0, '#% increased Mana Recovery Rate while affected by a Mana Flask', 'mana_recovery_rate_+%', NULL),
('attack_speed_+%_if_rare_or_unique_enemy_nearby', 0, 'attack_speed_+%', 'increased', 1.0, '[{"if":"state","key":"_if_rare_or_unique_enemy_nearby"}]', 'self', 1, 0, '#% increased Attack Speed while a Rare or Unique Enemy is Nearby', 'attack_speed_+%', NULL),
('critical_strike_multiplier_+_if_rare_or_unique_enemy_nearby', 0, 'base_critical_strike_multiplier_+', 'flat', 1.0, '[{"if":"state","key":"_if_rare_or_unique_enemy_nearby"}]', 'self', 1, 0, '+#% to Critical Strike Multiplier while a Rare or Unique Enemy is Nearby', 'base_critical_strike_multiplier_+', NULL),
('energy_shield_regeneration_rate_per_minute_if_rare_or_unique_enemy_nearby', 0, 'base_energy_shield_regeneration_rate_per_minute', 'flat', 1.0, '[{"if":"state","key":"_if_rare_or_unique_enemy_nearby"}]', 'self', 1, 0, 'Regenerate # Energy Shield per second while a Rare or Unique Enemy is Nearby', 'base_energy_shield_regeneration_rate_per_minute', NULL),
('action_speed_cannot_be_reduced_below_base_while_no_gems_in_boots', 0, 'action_speed_cannot_be_reduced_below_base', 'flag', 1.0, '[{"if":"state","is":"while_no_gems_in_boots"}]', 'self', 1, 0, 'Action Speed cannot be modified to below Base Value if your Boots have no Socketed Gems', 'action_speed_cannot_be_reduced_below_base', NULL),
('cannot_receive_elemental_ailments_while_no_gems_in_body_armour', 0, 'cannot_receive_elemental_ailments', 'flag', 1.0, '[{"if":"state","is":"while_no_gems_in_body_armour"}]', 'self', 1, 0, 'Cannot be affected by Elemental Ailments if your Body Armour has no Socketed Gems', 'cannot_receive_elemental_ailments', NULL),
('self_take_no_extra_damage_from_critical_strikes_while_no_gems_in_gloves', 0, 'self_take_no_extra_damage_from_critical_strikes', 'flag', 1.0, '[{"if":"state","is":"while_no_gems_in_gloves"}]', 'self', 1, 0, 'Take no Extra Damage from Critical Strikes if your Gloves have no Socketed Gems', 'self_take_no_extra_damage_from_critical_strikes', NULL);

UPDATE fx_stats SET handled = 'modifier', ref = 'fx_modifiers', why = NULL, fit = NULL
WHERE stat IN (
    'additional_damage_rolls_while_on_low_life',
    'additional_projectile_if_6_hunter_items',
    'ailment_damage_+%_per_equipped_elder_item',
    'always_frostburn_while_affected_by_hatred',
    'always_sap_while_affected_by_wrath',
    'always_scorch_while_affected_by_anger',
    '-%_of_your_elemental_damage_cannot_be_reflected_while_affected_by_purity_of_elements',
    '-%_of_your_physical_damage_cannot_be_reflected_while_affected_by_determination',
    'damage_taken_goes_to_mana_over_4_seconds_%_while_affected_by_clarity',
    'flask_life_recovery_+%_while_affected_by_vitality',
    'maximum_mana_%_to_add_to_energy_shield_while_affected_by_clarity',
    'regenerate_%_life_over_1_second_when_hit_while_affected_by_vitality',
    'unaffected_by_conductivity_while_affected_by_purity_of_lightning',
    'unaffected_by_elemental_weakness_while_affected_by_purity_of_elements',
    'unaffected_by_flammability_while_affected_by_purity_of_fire',
    'unaffected_by_frostbite_while_affected_by_purity_of_ice',
    'cannot_block_while_no_energy_shield',
    'elemental_damage_%_taken_as_chaos_if_4_hunter_items',
    'elemental_resistance_%_when_on_low_life',
    'global_evasion_rating_+_while_moving',
    'melee_critical_strike_multiplier_+_while_wielding_shield',
    'minimum_endurance_charges_while_on_low_life_+',
    'minimum_power_charges_while_on_low_life_+',
    'physical_damage_%_to_add_as_each_element_if_6_shaper_items',
    'you_and_nearby_allies_life_regeneration_rate_per_minute_%_if_have_blocked_recently',
    'local_energy_shield_regeneration_per_minute_%_if_crit_recently',
    'mana_recovery_rate_+%_while_affected_by_a_mana_flask',
    'attack_speed_+%_if_rare_or_unique_enemy_nearby',
    'critical_strike_multiplier_+_if_rare_or_unique_enemy_nearby',
    'energy_shield_regeneration_rate_per_minute_if_rare_or_unique_enemy_nearby',
    'action_speed_cannot_be_reduced_below_base_while_no_gems_in_boots',
    'cannot_receive_elemental_ailments_while_no_gems_in_body_armour',
    'self_take_no_extra_damage_from_critical_strikes_while_no_gems_in_gloves'
);

-- ====================================================================================================================
-- C. Per-Attribute & Item-Local Rows (fx_per_attribute, fx_item_local)
-- ====================================================================================================================

INSERT OR IGNORE INTO fx_per_attribute (stat, attribute, every, counts_as, scale, note) VALUES
('melee_physical_damage_+%_per_10_strength_while_fortified', 'strength', 10, 'melee_physical_damage_+%', 1, 'Fortify Mastery: #% increased Melee Physical Damage per 10 Strength while Fortified (gated by StatConditions)');

INSERT OR IGNORE INTO fx_item_local (stat, ord, slot, counts_as, scale, note) VALUES
('local_right_ring_slot_number_of_additional_chains_for_spell_projectiles', 0, 'right_ring', 'number_of_chains', 1, 'Snakepit right ring slot: Projectiles from Spells Chain +# additional times');

UPDATE fx_stats SET handled = 'modifier', ref = 'fx_per_attribute', why = NULL, fit = NULL
WHERE stat = 'melee_physical_damage_+%_per_10_strength_while_fortified';

UPDATE fx_stats SET handled = 'modifier', ref = 'fx_item_local', why = NULL, fit = NULL
WHERE stat = 'local_right_ring_slot_number_of_additional_chains_for_spell_projectiles';

-- ====================================================================================================================
-- D. 11 Event & Standing Effect Rules (fx_rules, engine = 'effects')
-- ====================================================================================================================

INSERT INTO fx_rules (id, book, title, replaces, status, origin, note, engine) VALUES
('witchfire_brew_despair_nearby', 'flasks', 'Creates a Despair Curse Aura during Effect', NULL, 'built', 'parts', 'Witchfire Brew: pulses Despair (ignoring curse limit) on nearby enemies during flask effect.', 'effects'),
('replica_witchfire_brew_vulnerability_nearby', 'flasks', 'Creates a Vulnerability Curse Aura during Effect', NULL, 'built', 'parts', 'Replica Witchfire Brew: pulses Vulnerability (ignoring curse limit) on nearby enemies during flask effect.', 'effects'),
('vinktar_self_shock_during_flask', 'flasks', 'You are Shocked during Effect', NULL, 'built', 'parts', 'Vessel of Vinktar: inflicts 50% Shock on self while flask is active.', 'effects'),
('xophs_heart_ash_nearby', 'nearby', 'Cover Enemies in Ash nearby', NULL, 'built', 'parts', 'Xoph''s Heart / Xoph''s Blood: nearby enemies are Covered in Ash.', 'effects'),
('singularity_hinder_nearby', 'nearby', 'Nearby Enemies are Hindered', NULL, 'built', 'parts', 'Singularity: applies movement speed penalty bundle to nearby enemies.', 'effects'),
('redeemer_nearby_blind', 'nearby', 'Nearby Enemies are Blinded (2 Redeemer Items)', NULL, 'built', 'parts', 'Influence set bonus: nearby enemies are Blinded while wearing 2 Redeemer items.', 'effects'),
('warlord_nearby_intimidate', 'nearby', 'Nearby Enemies are Intimidated (2 Warlord Items)', NULL, 'built', 'parts', 'Influence set bonus: nearby enemies are Intimidated while wearing 2 Warlord items.', 'effects'),
('onslaught_on_hit_max_frenzy', 'buffs', '#% chance to gain Onslaught on Hit while at Maximum Frenzy Charges', NULL, 'built', 'parts', 'Frenzy mastery / unique: gain Onslaught for 4s on hit while at max Frenzy charges.', 'effects'),
('intimidate_on_attack_hit_max_endurance', 'debuffs', '#% chance to Intimidate Enemies for 4s on Attack Hit at Max Endurance Charges', NULL, 'built', 'parts', 'Endurance mastery / unique: Intimidate on attack hit while at max Endurance charges.', 'effects'),
('arcane_surge_on_spell_hit_max_power', 'buffs', '#% chance to gain Arcane Surge on Spell Hit at Max Power Charges', NULL, 'built', 'parts', 'Power mastery / unique: gain Arcane Surge for 4s on spell hit while at max Power charges.', 'effects'),
('onslaught_during_flask_effect', 'flasks', 'Gain Onslaught during any Flask Effect', NULL, 'built', 'parts', 'Unique / belt mod: grants Onslaught while any flask effect is active.', 'effects');

INSERT INTO fx_rule_sources (rule, ord, kind, key) VALUES
('witchfire_brew_despair_nearby', 0, 'item', 'local_unique_flask_nearby_enemies_cursed_with_level_x_despair_during_flask_effect'),
('replica_witchfire_brew_vulnerability_nearby', 0, 'item', 'local_unique_flask_nearby_enemies_cursed_with_level_x_vulnerability_during_flask_effect'),
('vinktar_self_shock_during_flask', 0, 'item', 'local_unique_flask_shocked_during_flask_effect'),
('xophs_heart_ash_nearby', 0, 'item', 'local_display_nearby_enemies_are_covered_in_ash'),
('singularity_hinder_nearby', 0, 'item', 'local_display_nearby_enemies_movement_speed_+%'),
('redeemer_nearby_blind', 0, 'stat', 'nearby_enemies_are_blinded_if_2_redeemer_items'),
('warlord_nearby_intimidate', 0, 'stat', 'nearby_enemies_are_intimidated_if_2_warlord_items'),
('onslaught_on_hit_max_frenzy', 0, 'stat', 'gain_onslaught_on_hit_chance_while_at_maximum_frenzy_charges_%'),
('intimidate_on_attack_hit_max_endurance', 0, 'stat', 'intimidate_on_hit_chance_with_attacks_while_at_maximum_endurance_charges_%'),
('arcane_surge_on_spell_hit_max_power', 0, 'stat', 'gain_arcane_surge_on_hit_chance_with_spells_while_at_maximum_power_charges_%'),
('onslaught_during_flask_effect', 0, 'stat', 'gain_onslaught_during_flask_effect');

INSERT INTO fx_rule_when (rule, ord, trigger, args) VALUES
('witchfire_brew_despair_nearby', 0, 'active', '{}'),
('replica_witchfire_brew_vulnerability_nearby', 0, 'active', '{}'),
('vinktar_self_shock_during_flask', 0, 'active', '{}'),
('xophs_heart_ash_nearby', 0, 'active', '{}'),
('singularity_hinder_nearby', 0, 'active', '{}'),
('redeemer_nearby_blind', 0, 'active', '{}'),
('warlord_nearby_intimidate', 0, 'active', '{}'),
('onslaught_on_hit_max_frenzy', 0, 'hit', '{}'),
('intimidate_on_attack_hit_max_endurance', 0, 'hit', '{}'),
('arcane_surge_on_spell_hit_max_power', 0, 'hit', '{}'),
('onslaught_during_flask_effect', 0, 'active', '{}');

INSERT INTO fx_rule_if (rule, grp, ord, condition, negate, args) VALUES
('onslaught_on_hit_max_frenzy', 0, 0, 'chance', 0, '{"percent":{"from":"roll"}}'),
('intimidate_on_attack_hit_max_endurance', 0, 0, 'skill_type', 0, '{"is":"attack"}'),
('intimidate_on_attack_hit_max_endurance', 0, 1, 'chance', 0, '{"percent":{"from":"roll"}}'),
('arcane_surge_on_spell_hit_max_power', 0, 0, 'skill_type', 0, '{"is":"spell"}'),
('arcane_surge_on_spell_hit_max_power', 0, 1, 'chance', 0, '{"percent":{"from":"roll"}}'),
('onslaught_during_flask_effect', 0, 0, 'during_flask', 0, '{"which":"any"}');

INSERT INTO fx_rule_do (rule, ord, action, args, target, target_args, value, timers) VALUES
('witchfire_brew_despair_nearby', 0, 'curse', '{"curse":"Despair","ignore":"curse_limit"}', 'enemies_near', '{"radius":40}', '{"from":"roll"}', '[{"timer":"repeat","seconds":1},{"timer":"duration","seconds":2}]'),
('replica_witchfire_brew_vulnerability_nearby', 0, 'curse', '{"curse":"Vulnerability","ignore":"curse_limit"}', 'enemies_near', '{"radius":40}', '{"from":"roll"}', '[{"timer":"repeat","seconds":1},{"timer":"duration","seconds":2}]'),
('vinktar_self_shock_during_flask', 0, 'ailment', '{"ailment":"shock"}', 'self', '{}', '50', '[{"timer":"repeat","seconds":1},{"timer":"duration","seconds":2}]'),
('xophs_heart_ash_nearby', 0, 'debuff', '{"debuff":"covered_in_ash"}', 'enemies_near', '{"radius":60}', '{}', '[{"timer":"repeat","seconds":1},{"timer":"duration","seconds":2}]'),
('singularity_hinder_nearby', 0, 'grant', '{"bundle":{"name":"Singularity Hinder","stats":{"base_movement_velocity_+%":{"from":"roll"}}}}', 'enemies_near', '{"radius":60}', '{}', '[]'),
('redeemer_nearby_blind', 0, 'debuff', '{"debuff":"blinded"}', 'enemies_near', '{"radius":60}', '{}', '[{"timer":"repeat","seconds":1},{"timer":"duration","seconds":2}]'),
('warlord_nearby_intimidate', 0, 'debuff', '{"debuff":"intimidated"}', 'enemies_near', '{"radius":60}', '{}', '[{"timer":"repeat","seconds":1},{"timer":"duration","seconds":2}]'),
('onslaught_on_hit_max_frenzy', 0, 'buff', '{"buff":"onslaught"}', 'self', '{}', '{}', '[{"timer":"duration","seconds":4}]'),
('intimidate_on_attack_hit_max_endurance', 0, 'debuff', '{"debuff":"intimidated"}', 'enemy', '{}', '{}', '[{"timer":"duration","seconds":4}]'),
('arcane_surge_on_spell_hit_max_power', 0, 'buff', '{"buff":"arcane_surge"}', 'self', '{}', '{}', '[{"timer":"duration","seconds":4}]'),
('onslaught_during_flask_effect', 0, 'buff', '{"buff":"onslaught"}', 'self', '{}', '{}', '[{"timer":"repeat","seconds":1},{"timer":"duration","seconds":2}]');

UPDATE fx_stats SET handled = 'rule', ref = CASE stat
    WHEN 'local_unique_flask_nearby_enemies_cursed_with_level_x_despair_during_flask_effect' THEN 'witchfire_brew_despair_nearby'
    WHEN 'local_unique_flask_nearby_enemies_cursed_with_level_x_vulnerability_during_flask_effect' THEN 'replica_witchfire_brew_vulnerability_nearby'
    WHEN 'local_unique_flask_shocked_during_flask_effect' THEN 'vinktar_self_shock_during_flask'
    WHEN 'local_display_nearby_enemies_are_covered_in_ash' THEN 'xophs_heart_ash_nearby'
    WHEN 'local_display_nearby_enemies_movement_speed_+%' THEN 'singularity_hinder_nearby'
    WHEN 'nearby_enemies_are_blinded_if_2_redeemer_items' THEN 'redeemer_nearby_blind'
    WHEN 'nearby_enemies_are_intimidated_if_2_warlord_items' THEN 'warlord_nearby_intimidate'
    WHEN 'gain_onslaught_on_hit_chance_while_at_maximum_frenzy_charges_%' THEN 'onslaught_on_hit_max_frenzy'
    WHEN 'intimidate_on_hit_chance_with_attacks_while_at_maximum_endurance_charges_%' THEN 'intimidate_on_attack_hit_max_endurance'
    WHEN 'gain_arcane_surge_on_hit_chance_with_spells_while_at_maximum_power_charges_%' THEN 'arcane_surge_on_spell_hit_max_power'
    WHEN 'gain_onslaught_during_flask_effect' THEN 'onslaught_during_flask_effect'
    END, why = NULL, fit = NULL
WHERE stat IN (
    'local_unique_flask_nearby_enemies_cursed_with_level_x_despair_during_flask_effect',
    'local_unique_flask_nearby_enemies_cursed_with_level_x_vulnerability_during_flask_effect',
    'local_unique_flask_shocked_during_flask_effect',
    'local_display_nearby_enemies_are_covered_in_ash',
    'local_display_nearby_enemies_movement_speed_+%',
    'nearby_enemies_are_blinded_if_2_redeemer_items',
    'nearby_enemies_are_intimidated_if_2_warlord_items',
    'gain_onslaught_on_hit_chance_while_at_maximum_frenzy_charges_%',
    'intimidate_on_hit_chance_with_attacks_while_at_maximum_endurance_charges_%',
    'gain_arcane_surge_on_hit_chance_with_spells_while_at_maximum_power_charges_%',
    'gain_onslaught_during_flask_effect'
);

-- ====================================================================================================================
-- E. Newly Wired Wave 1 C# Stats (fx_stats)
-- ====================================================================================================================

UPDATE fx_stats SET handled = 'code', ref = 'ReflectAndThorns.cs', why = NULL, fit = NULL
WHERE stat IN (
    '-%_of_your_fire_damage_cannot_be_reflected_while_affected_by_purity_of_fire',
    '-%_of_your_cold_damage_cannot_be_reflected_while_affected_by_purity_of_ice',
    '-%_of_your_lightning_damage_cannot_be_reflected_while_affected_by_purity_of_lightning'
);

UPDATE fx_stats SET handled = 'code', ref = 'LeechLimits.cs', why = NULL, fit = NULL
WHERE stat = 'maximum_es_leech_rate_+1%_per_6_stat_value_while_affected_by_zealotry';

UPDATE fx_stats SET handled = 'code', ref = 'ItemUtilityFlaskSources.cs', why = NULL, fit = NULL
WHERE stat IN (
    'local_grant_perfect_agony_during_flask_effect',
    'local_flask_life_leech_is_instant_during_flask_effect',
    'local_unique_flask_leech_is_instant_during_flask_effect',
    'local_unique_flask_vaal_skill_damage_+%_final_during_flask_effect',
    'local_unique_flask_vaal_skill_does_not_apply_soul_gain_prevention_during_flask_effect',
    'local_unique_flask_vaal_skill_soul_cost_+%_during_flask_effect',
    'local_unique_flask_vaal_skill_soul_gain_preventation_duration_+%_during_flask_effect',
    'local_unique_flask_additional_maximum_all_elemental_resistances_%_while_healing'
);

UPDATE fx_stats SET handled = 'code', ref = 'FlaskRecovery.cs', why = NULL, fit = NULL
WHERE stat IN (
    'life_flask_recovery_is_instant_while_on_low_life',
    'mana_flask_recovery_is_instant_while_on_low_mana'
);

UPDATE fx_stats SET handled = 'code', ref = 'HitRollModifiers.cs', why = NULL, fit = NULL
WHERE stat IN (
    'extra_damage_rolls_with_cold_damage_if_have_suppressed_spell_damage_recently',
    'extra_damage_rolls_with_fire_damage_if_have_blocked_attack_recently',
    'elemental_damage_additional_rolls_lucky_shocked',
    'local_treat_treat_enemy_chaos_resistances_as_negated_on_hit'
);

UPDATE fx_stats SET handled = 'code', ref = 'AttackAccuracyProfile.cs', why = NULL, fit = NULL
WHERE stat IN (
    'melee_hits_cannot_be_evaded_while_wielding_sword',
    'local_hits_with_this_weapon_always_hit_if_have_blocked_recently'
);

UPDATE fx_stats SET handled = 'code', ref = 'CharacterStats.cs', why = NULL, fit = NULL
WHERE stat IN (
    'defences_are_zero',
    'reliquarian_accuracy_rating_+%_final_while_at_maximum_frenzy_charges'
);

UPDATE fx_stats SET handled = 'code', ref = 'ResistanceOvercap.cs', why = NULL, fit = NULL
WHERE stat = 'armour_increased_by_overcapped_fire_resistance';

UPDATE fx_stats SET handled = 'code', ref = 'CullingStrike.cs', why = NULL, fit = NULL
WHERE stat IN (
    'hits_can_only_kill_frozen_enemies',
    'bow_attacks_have_culling_strike',
    'local_culling_strike_if_crit_recently'
);

UPDATE fx_stats SET handled = 'code', ref = 'AttributeOffenceSources.cs', why = NULL, fit = NULL
WHERE stat IN (
    'poison_duration_+%_with_over_150_intelligence',
    'projectile_attack_damage_+%_with_at_least_200_dex'
);
