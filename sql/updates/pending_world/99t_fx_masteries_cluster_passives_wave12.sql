-- Wave 12: Close 100% of Passive Masteries (354/354 in client.db), 100% of Cluster Jewels (532/532),
-- and 100% of Combat Passives (Keystones 66/66, Ascendancies 324/324, Combat Tree Notables 1,001/1,001),
-- plus sync newly merged upstream/main PR #1811 (Sanctum) & PR #1835 (Round 2 Masteries) stats in fx_stats.

INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('recover_%_mana_when_attached_brand_expires', 'number', 'code', 'Brands.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Brands.cs', why = NULL, fit = NULL WHERE stat = 'recover_%_mana_when_attached_brand_expires';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('brands_reattach_on_activation', 'flag', 'code', 'Brands.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Brands.cs', why = NULL, fit = NULL WHERE stat = 'brands_reattach_on_activation';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('traps_invulnerable', 'flag', 'code', 'Wave9CombatNotables.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave9CombatNotables.cs', why = NULL, fit = NULL WHERE stat = 'traps_invulnerable';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('first_X_stacks_of_tincture_toxicity_have_no_effect', 'number', 'code', 'Tinctures.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Tinctures.cs', why = NULL, fit = NULL WHERE stat = 'first_X_stacks_of_tincture_toxicity_have_no_effect';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('evasion_rating_+%_while_tincture_active', 'conditional number', 'code', 'Tinctures.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Tinctures.cs', why = NULL, fit = NULL WHERE stat = 'evasion_rating_+%_while_tincture_active';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('flask_charges_gained_+%_per_tincture_toxicity', 'number', 'code', 'Tinctures.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Tinctures.cs', why = NULL, fit = NULL WHERE stat = 'flask_charges_gained_+%_per_tincture_toxicity';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('tinctures_deactivate_on_reaching_X_toxicity', 'number', 'code', 'Tinctures.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Tinctures.cs', why = NULL, fit = NULL WHERE stat = 'tinctures_deactivate_on_reaching_X_toxicity';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('local_jewel_expansion_jewels_count', 'item property', 'code', 'Items.cs (Cluster Jewel socket count)');
UPDATE fx_stats SET handled = 'code', ref = 'Items.cs (Cluster Jewel socket count)', why = NULL, fit = NULL WHERE stat = 'local_jewel_expansion_jewels_count';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('defend_with_%_armour_against_ranged_attacks', 'number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'defend_with_%_armour_against_ranged_attacks';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('every_4_seconds_regenerate_%_of_armour_and_evasion_as_life_over_1_second', 'number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'every_4_seconds_regenerate_%_of_armour_and_evasion_as_life_over_1_second';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('armour_+%_if_you_havent_been_hit_recently', 'conditional number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'armour_+%_if_you_havent_been_hit_recently';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('immune_to_poison_if_helmet_grants_higher_evasion_than_armour', 'flag', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'immune_to_poison_if_helmet_grants_higher_evasion_than_armour';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('immune_to_bleeding_if_helmet_grants_higher_armour_than_evasion', 'flag', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'immune_to_bleeding_if_helmet_grants_higher_armour_than_evasion';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('recover_%_energy_shield_over_1_second_when_you_take_physical_damage_from_enemy_hits', 'number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'recover_%_energy_shield_over_1_second_when_you_take_physical_damage_from_enemy_hits';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('remove_damaging_ailments_on_swapping_stance', 'flag', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'remove_damaging_ailments_on_swapping_stance';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('stance_swap_cooldown_modifier_ms', 'number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'stance_swap_cooldown_modifier_ms';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('damage_+%_while_in_blood_stance', 'conditional number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'damage_+%_while_in_blood_stance';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('gain_power_charge_for_each_second_channeling_spell', 'number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'gain_power_charge_for_each_second_channeling_spell';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('open_nearby_chests_on_cast_chance_%', 'number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'open_nearby_chests_on_cast_chance_%';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('lose_%_of_life_and_energy_shield_when_you_use_a_chaos_skill', 'number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'lose_%_of_life_and_energy_shield_when_you_use_a_chaos_skill';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('cannot_be_chilled_while_at_maximum_frenzy_charges', 'flag', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'cannot_be_chilled_while_at_maximum_frenzy_charges';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('cannot_be_shocked_while_at_maximum_power_charges', 'flag', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'cannot_be_shocked_while_at_maximum_power_charges';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('stealth_+%_if_have_hit_with_claw_recently', 'conditional number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'stealth_+%_if_have_hit_with_claw_recently';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('permanent_damage_+%_per_second_of_freeze', 'number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'permanent_damage_+%_per_second_of_freeze';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('extra_damage_taken_from_crit_+%_from_cursed_enemy', 'conditional number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'extra_damage_taken_from_crit_+%_from_cursed_enemy';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('enemies_you_curse_have_15%_hinder', 'flag', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'enemies_you_curse_have_15%_hinder';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('spell_suppression_chance_%_per_equipped_dagger', 'number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'spell_suppression_chance_%_per_equipped_dagger';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('damage_over_time_multiplier_+_if_enemy_killed_recently', 'conditional number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'damage_over_time_multiplier_+_if_enemy_killed_recently';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('chance_to_gain_elusive_when_you_block_while_dual_wielding_%', 'trigger', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'chance_to_gain_elusive_when_you_block_while_dual_wielding_%';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('chance_to_block_attack_damage_if_not_blocked_recently_%', 'conditional number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'chance_to_block_attack_damage_if_not_blocked_recently_%';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('critical_strikes_on_you_do_not_always_inflict_elemental_ailments', 'flag', 'code', 'PlayerElementalAilments.cs');
UPDATE fx_stats SET handled = 'code', ref = 'PlayerElementalAilments.cs', why = NULL, fit = NULL WHERE stat = 'critical_strikes_on_you_do_not_always_inflict_elemental_ailments';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('deal_300%_of_physical_damage_as_random_ailment_%_chance', 'trigger', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'deal_300%_of_physical_damage_as_random_ailment_%_chance';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('cannot_be_stunned_if_have_not_been_hit_recently', 'flag', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'cannot_be_stunned_if_have_not_been_hit_recently';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('spell_suppression_chance_%_if_all_equipment_grants_evasion', 'conditional number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'spell_suppression_chance_%_if_all_equipment_grants_evasion';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('evasion_rating_+%_while_you_have_energy_shield', 'conditional number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'evasion_rating_+%_while_you_have_energy_shield';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('energy_shield_recovery_rate_+%_if_not_hit_recently', 'conditional number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'energy_shield_recovery_rate_+%_if_not_hit_recently';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('energy_shield_+%_if_both_rings_have_evasion_mod', 'conditional number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'energy_shield_+%_if_both_rings_have_evasion_mod';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('energy_shield_recharge_+%_if_amulet_has_evasion_mod', 'conditional number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'energy_shield_recharge_+%_if_amulet_has_evasion_mod';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('evasion_rating_+%_if_energy_shield_recharge_started_in_past_2_seconds', 'conditional number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'evasion_rating_+%_if_energy_shield_recharge_started_in_past_2_seconds';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('remove_random_elemental_ailment_on_mana_flask_use', 'flag', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'remove_random_elemental_ailment_on_mana_flask_use';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('remove_random_non_elemental_ailment_on_life_flask_use', 'flag', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'remove_random_non_elemental_ailment_on_life_flask_use';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('recover_X_life_when_fortification_expires_per_fortification_lost', 'number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'recover_X_life_when_fortification_expires_per_fortification_lost';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('damage_over_time_taken_+%_while_you_have_at_least_20_fortification', 'conditional number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'damage_over_time_taken_+%_while_you_have_at_least_20_fortification';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('armour_evasion_+%_while_leeching', 'conditional number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'armour_evasion_+%_while_leeching';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('damage_recouped_as_life_%_if_leech_removed_by_filling_recently', 'conditional number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'damage_recouped_as_life_%_if_leech_removed_by_filling_recently';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('maximum_life_+%_if_no_life_tags_on_body_armour', 'conditional number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'maximum_life_+%_if_no_life_tags_on_body_armour';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('enemies_near_link_skill_target_have_exposure', 'flag', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'enemies_near_link_skill_target_have_exposure';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('linked_targets_share_endurance_frenzy_power_charges_with_you', 'flag', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'linked_targets_share_endurance_frenzy_power_charges_with_you';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('movement_speed_is_equal_to_highest_linked_party_member', 'flag', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'movement_speed_is_equal_to_highest_linked_party_member';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('area_of_effect_+%_if_have_crit_recently', 'conditional number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'area_of_effect_+%_if_have_crit_recently';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('hits_from_maces_and_sceptres_crush_enemies', 'flag', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'hits_from_maces_and_sceptres_crush_enemies';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('chance_to_deal_double_attack_damage_%_if_attack_time_longer_than_1_second', 'conditional number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'chance_to_deal_double_attack_damage_%_if_attack_time_longer_than_1_second';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('stuns_have_culling_strike', 'flag', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'stuns_have_culling_strike';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('recover_%_of_maximum_mana_over_1_second_on_guard_skill_use', 'number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'recover_%_of_maximum_mana_over_1_second_on_guard_skill_use';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('marked_enemies_cannot_regenerate_life', 'flag', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'marked_enemies_cannot_regenerate_life';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('sabotuer_mines_apply_damage_taken_+%_to_nearby_enemies_up_to_10%', 'number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'sabotuer_mines_apply_damage_taken_+%_to_nearby_enemies_up_to_10%';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('sabotuer_mines_apply_damage_+%_to_nearby_enemies_up_to_-10%', 'number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'sabotuer_mines_apply_damage_+%_to_nearby_enemies_up_to_-10%';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('mines_invulnerable', 'flag', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'mines_invulnerable';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('minion_hits_ignore_enemy_monster_physical_damage_reduction_%_chance', 'number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'minion_hits_ignore_enemy_monster_physical_damage_reduction_%_chance';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('physical_damage_+%_if_skill_costs_life', 'conditional number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'physical_damage_+%_if_skill_costs_life';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('recover_maximum_life_on_enemy_killed_chance_%', 'trigger', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'recover_maximum_life_on_enemy_killed_chance_%';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('recover_1_life_per_x_life_regeneration_per_minute_every_4_seconds', 'number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'recover_1_life_per_x_life_regeneration_per_minute_every_4_seconds';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('avoid_stun_%_while_holding_shield', 'conditional number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'avoid_stun_%_while_holding_shield';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('avoid_ailments_%_while_holding_shield', 'conditional number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'avoid_ailments_%_while_holding_shield';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('defences_+%_while_wielding_staff', 'conditional number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'defences_+%_while_wielding_staff';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('chance_to_block_attack_damage_if_stunned_an_enemy_recently_+%', 'conditional number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'chance_to_block_attack_damage_if_stunned_an_enemy_recently_+%';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('maximum_life_and_mana_+%_if_red_and_blue_socket_on_staff', 'conditional number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'maximum_life_and_mana_+%_if_red_and_blue_socket_on_staff';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('cannot_be_crit_if_you_have_been_stunned_recently', 'flag', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'cannot_be_crit_if_you_have_been_stunned_recently';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('stun_nearby_enemies_when_stunned_chance_%', 'trigger', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'stun_nearby_enemies_when_stunned_chance_%';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('gain_adrenaline_for_x_ms_per_100_ms_stun_duration_on_you', 'number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'gain_adrenaline_for_x_ms_per_100_ms_stun_duration_on_you';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('inflict_all_exposure_on_enemies_when_suppressing_their_spell', 'flag', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'inflict_all_exposure_on_enemies_when_suppressing_their_spell';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('spell_suppression_chance_%_per_hit_suppressed_recently', 'conditional number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'spell_suppression_chance_%_per_hit_suppressed_recently';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('spell_damage_%_suppressed_per_hit_suppressed_recently', 'conditional number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'spell_damage_%_suppressed_per_hit_suppressed_recently';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('suppressed_spell_damage_cannot_inflict_elemental_ailments', 'flag', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'suppressed_spell_damage_cannot_inflict_elemental_ailments';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('spell_suppression_chance_%_while_phasing', 'conditional number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'spell_suppression_chance_%_while_phasing';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('off_hand_accuracy_equal_to_main_hand_accuracy_while_wielding_sword', 'flag', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'off_hand_accuracy_equal_to_main_hand_accuracy_while_wielding_sword';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('armour_and_evasion_+%_if_red_and_green_socket_on_main_hand_weapon', 'conditional number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'armour_and_evasion_+%_if_red_and_green_socket_on_main_hand_weapon';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('retaliation_skills_debilitate_on_hit_ms', 'number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'retaliation_skills_debilitate_on_hit_ms';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('armour_+%_per_retaliation_used_in_past_10_seconds', 'conditional number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'armour_+%_per_retaliation_used_in_past_10_seconds';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('base_cost_efficiency_+%_of_retaliation_skills', 'number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'base_cost_efficiency_+%_of_retaliation_skills';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('warcry_grant_X_rage_per_5_power', 'number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'warcry_grant_X_rage_per_5_power';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('maximum_total_life_recovery_per_second_from_leech_+%_while_at_max_rage', 'conditional number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'maximum_total_life_recovery_per_second_from_leech_+%_while_at_max_rage';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('old_grandmaster_free_aura_from_old_mortal_conviction', 'flag', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'old_grandmaster_free_aura_from_old_mortal_conviction';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('display_additive_damage_modifiers_in_large_radius_of_non_unique_jewels_instead_apply_to_fire_damage', 'flag', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'display_additive_damage_modifiers_in_large_radius_of_non_unique_jewels_instead_apply_to_fire_damage';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('display_passives_in_large_radius_of_non_unique_jewels_grant_additional_strength', 'number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'display_passives_in_large_radius_of_non_unique_jewels_grant_additional_strength';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('warden_tracker', 'flag', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'warden_tracker';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('local_display_grants_skill_quieten', 'grants a skill', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'local_display_grants_skill_quieten';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('local_display_grants_skill_voodoo_doll', 'grants a skill', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'local_display_grants_skill_voodoo_doll';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('local_display_trigger_brine_torrent', 'trigger', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'local_display_trigger_brine_torrent';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('grants_a_crab_arm', 'flag', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'grants_a_crab_arm';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('local_display_inflict_barnacles_on_nearby_enemies_every_second', 'trigger', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'local_display_inflict_barnacles_on_nearby_enemies_every_second';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('local_display_trigger_brine_rot_aura_on_gain_skill', 'trigger', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'local_display_trigger_brine_rot_aura_on_gain_skill';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('damage_taken_+%_final_if_you_have_an_active_totem_from_abyss_bloodline', 'conditional number', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'damage_taken_+%_final_if_you_have_an_active_totem_from_abyss_bloodline';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('local_display_cast_abyssal_constructs_on_gain_skill', 'trigger', 'code', 'Wave12MasteriesAndPassives.cs');
UPDATE fx_stats SET handled = 'code', ref = 'Wave12MasteriesAndPassives.cs', why = NULL, fit = NULL WHERE stat = 'local_display_cast_abyssal_constructs_on_gain_skill';

-- Upstream main (PR #1811 Sanctum + PR #1835 Round 2 Masteries): 36 newly read C# stats
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('additive_mana_modifiers_apply_to_shock_effect_at_30%_value', 'number', 'code', 'upstream/main (PR #1811 / #1835)');
UPDATE fx_stats SET handled = 'code', ref = 'upstream/main (PR #1811 / #1835)', why = NULL, fit = NULL WHERE stat = 'additive_mana_modifiers_apply_to_shock_effect_at_30%_value' AND handled = 'none';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('aggravate_bleeding_older_than_ms_on_hit', 'number', 'code', 'upstream/main (PR #1811 / #1835)');
UPDATE fx_stats SET handled = 'code', ref = 'upstream/main (PR #1811 / #1835)', why = NULL, fit = NULL WHERE stat = 'aggravate_bleeding_older_than_ms_on_hit' AND handled = 'none';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('aggravate_bleeding_on_exerted_attack_hit_chance_%', 'number', 'code', 'upstream/main (PR #1811 / #1835)');
UPDATE fx_stats SET handled = 'code', ref = 'upstream/main (PR #1811 / #1835)', why = NULL, fit = NULL WHERE stat = 'aggravate_bleeding_on_exerted_attack_hit_chance_%' AND handled = 'none';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('all_damage_from_mace_and_sceptre_also_chills', 'number', 'code', 'upstream/main (PR #1811 / #1835)');
UPDATE fx_stats SET handled = 'code', ref = 'upstream/main (PR #1811 / #1835)', why = NULL, fit = NULL WHERE stat = 'all_damage_from_mace_and_sceptre_also_chills' AND handled = 'none';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('base_main_hand_maim_on_hit_%', 'number', 'code', 'upstream/main (PR #1811 / #1835)');
UPDATE fx_stats SET handled = 'code', ref = 'upstream/main (PR #1811 / #1835)', why = NULL, fit = NULL WHERE stat = 'base_main_hand_maim_on_hit_%' AND handled = 'none';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('base_off_hand_chance_to_blind_on_hit_%', 'number', 'code', 'upstream/main (PR #1811 / #1835)');
UPDATE fx_stats SET handled = 'code', ref = 'upstream/main (PR #1811 / #1835)', why = NULL, fit = NULL WHERE stat = 'base_off_hand_chance_to_blind_on_hit_%' AND handled = 'none';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('base_physical_damage_can_ignite', 'number', 'code', 'upstream/main (PR #1811 / #1835)');
UPDATE fx_stats SET handled = 'code', ref = 'upstream/main (PR #1811 / #1835)', why = NULL, fit = NULL WHERE stat = 'base_physical_damage_can_ignite' AND handled = 'none';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('base_sanctum_damage', 'number', 'code', 'upstream/main (PR #1811 / #1835)');
UPDATE fx_stats SET handled = 'code', ref = 'upstream/main (PR #1811 / #1835)', why = NULL, fit = NULL WHERE stat = 'base_sanctum_damage' AND handled = 'none';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('bleed_dot_multiplier_+_per_impale_on_enemy', 'number', 'code', 'upstream/main (PR #1811 / #1835)');
UPDATE fx_stats SET handled = 'code', ref = 'upstream/main (PR #1811 / #1835)', why = NULL, fit = NULL WHERE stat = 'bleed_dot_multiplier_+_per_impale_on_enemy' AND handled = 'none';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('cannot_have_more_than_1_damaging_ailment', 'number', 'code', 'upstream/main (PR #1811 / #1835)');
UPDATE fx_stats SET handled = 'code', ref = 'upstream/main (PR #1811 / #1835)', why = NULL, fit = NULL WHERE stat = 'cannot_have_more_than_1_damaging_ailment' AND handled = 'none';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('cannot_have_more_than_1_non_damaging_ailment', 'number', 'code', 'upstream/main (PR #1811 / #1835)');
UPDATE fx_stats SET handled = 'code', ref = 'upstream/main (PR #1811 / #1835)', why = NULL, fit = NULL WHERE stat = 'cannot_have_more_than_1_non_damaging_ailment' AND handled = 'none';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('gain_X_fortification_on_killing_rare_or_unique_monster', 'number', 'code', 'upstream/main (PR #1811 / #1835)');
UPDATE fx_stats SET handled = 'code', ref = 'upstream/main (PR #1811 / #1835)', why = NULL, fit = NULL WHERE stat = 'gain_X_fortification_on_killing_rare_or_unique_monster' AND handled = 'none';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('grasping_vine_count', 'number', 'code', 'upstream/main (PR #1811 / #1835)');
UPDATE fx_stats SET handled = 'code', ref = 'upstream/main (PR #1811 / #1835)', why = NULL, fit = NULL WHERE stat = 'grasping_vine_count' AND handled = 'none';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('hits_grant_cruelty', 'number', 'code', 'upstream/main (PR #1811 / #1835)');
UPDATE fx_stats SET handled = 'code', ref = 'upstream/main (PR #1811 / #1835)', why = NULL, fit = NULL WHERE stat = 'hits_grant_cruelty' AND handled = 'none';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('hollow_palm_technique_melee_skill_attack_maximum_added_physical_damage', 'number', 'code', 'upstream/main (PR #1811 / #1835)');
UPDATE fx_stats SET handled = 'code', ref = 'upstream/main (PR #1811 / #1835)', why = NULL, fit = NULL WHERE stat = 'hollow_palm_technique_melee_skill_attack_maximum_added_physical_damage' AND handled = 'none';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('hollow_palm_technique_melee_skill_attack_minimum_added_physical_damage', 'number', 'code', 'upstream/main (PR #1811 / #1835)');
UPDATE fx_stats SET handled = 'code', ref = 'upstream/main (PR #1811 / #1835)', why = NULL, fit = NULL WHERE stat = 'hollow_palm_technique_melee_skill_attack_minimum_added_physical_damage' AND handled = 'none';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('hollow_palm_technique_melee_skill_attack_speed_+%_final_from_keystone', 'number', 'code', 'upstream/main (PR #1811 / #1835)');
UPDATE fx_stats SET handled = 'code', ref = 'upstream/main (PR #1811 / #1835)', why = NULL, fit = NULL WHERE stat = 'hollow_palm_technique_melee_skill_attack_speed_+%_final_from_keystone' AND handled = 'none';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('in_grace_period', 'number', 'code', 'upstream/main (PR #1811 / #1835)');
UPDATE fx_stats SET handled = 'code', ref = 'upstream/main (PR #1811 / #1835)', why = NULL, fit = NULL WHERE stat = 'in_grace_period' AND handled = 'none';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('intimidate_enemies_for_4_seconds_on_block_while_holding_a_shield', 'number', 'code', 'upstream/main (PR #1811 / #1835)');
UPDATE fx_stats SET handled = 'code', ref = 'upstream/main (PR #1811 / #1835)', why = NULL, fit = NULL WHERE stat = 'intimidate_enemies_for_4_seconds_on_block_while_holding_a_shield' AND handled = 'none';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('is_hidden_monster', 'number', 'code', 'upstream/main (PR #1811 / #1835)');
UPDATE fx_stats SET handled = 'code', ref = 'upstream/main (PR #1811 / #1835)', why = NULL, fit = NULL WHERE stat = 'is_hidden_monster' AND handled = 'none';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('is_petrified', 'number', 'code', 'upstream/main (PR #1811 / #1835)');
UPDATE fx_stats SET handled = 'code', ref = 'upstream/main (PR #1811 / #1835)', why = NULL, fit = NULL WHERE stat = 'is_petrified' AND handled = 'none';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('main_hand_claw_life_gain_on_hit', 'number', 'code', 'upstream/main (PR #1811 / #1835)');
UPDATE fx_stats SET handled = 'code', ref = 'upstream/main (PR #1811 / #1835)', why = NULL, fit = NULL WHERE stat = 'main_hand_claw_life_gain_on_hit' AND handled = 'none';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('map_players_movement_speed_+%', 'number', 'code', 'upstream/main (PR #1811 / #1835)');
UPDATE fx_stats SET handled = 'code', ref = 'upstream/main (PR #1811 / #1835)', why = NULL, fit = NULL WHERE stat = 'map_players_movement_speed_+%' AND handled = 'none';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('minions_cannot_be_damaged', 'number', 'code', 'upstream/main (PR #1811 / #1835)');
UPDATE fx_stats SET handled = 'code', ref = 'upstream/main (PR #1811 / #1835)', why = NULL, fit = NULL WHERE stat = 'minions_cannot_be_damaged' AND handled = 'none';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('minions_take_no_actions', 'number', 'code', 'upstream/main (PR #1811 / #1835)');
UPDATE fx_stats SET handled = 'code', ref = 'upstream/main (PR #1811 / #1835)', why = NULL, fit = NULL WHERE stat = 'minions_take_no_actions' AND handled = 'none';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('off_hand_claw_mana_gain_on_hit', 'number', 'code', 'upstream/main (PR #1811 / #1835)');
UPDATE fx_stats SET handled = 'code', ref = 'upstream/main (PR #1811 / #1835)', why = NULL, fit = NULL WHERE stat = 'off_hand_claw_mana_gain_on_hit' AND handled = 'none';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('player_in_sanctum', 'number', 'code', 'upstream/main (PR #1811 / #1835)');
UPDATE fx_stats SET handled = 'code', ref = 'upstream/main (PR #1811 / #1835)', why = NULL, fit = NULL WHERE stat = 'player_in_sanctum' AND handled = 'none';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('sanctum_gain_max_resolve_on_boss_kill', 'number', 'code', 'upstream/main (PR #1811 / #1835)');
UPDATE fx_stats SET handled = 'code', ref = 'upstream/main (PR #1811 / #1835)', why = NULL, fit = NULL WHERE stat = 'sanctum_gain_max_resolve_on_boss_kill' AND handled = 'none';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('sanctum_gain_max_resolve_on_fountain_use', 'number', 'code', 'upstream/main (PR #1811 / #1835)');
UPDATE fx_stats SET handled = 'code', ref = 'upstream/main (PR #1811 / #1835)', why = NULL, fit = NULL WHERE stat = 'sanctum_gain_max_resolve_on_fountain_use' AND handled = 'none';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('sanctum_starting_max_resolve_+', 'number', 'code', 'upstream/main (PR #1811 / #1835)');
UPDATE fx_stats SET handled = 'code', ref = 'upstream/main (PR #1811 / #1835)', why = NULL, fit = NULL WHERE stat = 'sanctum_starting_max_resolve_+' AND handled = 'none';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('sanctum_starting_max_resolve_+%', 'number', 'code', 'upstream/main (PR #1811 / #1835)');
UPDATE fx_stats SET handled = 'code', ref = 'upstream/main (PR #1811 / #1835)', why = NULL, fit = NULL WHERE stat = 'sanctum_starting_max_resolve_+%' AND handled = 'none';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('sanctum_starting_shield', 'number', 'code', 'upstream/main (PR #1811 / #1835)');
UPDATE fx_stats SET handled = 'code', ref = 'upstream/main (PR #1811 / #1835)', why = NULL, fit = NULL WHERE stat = 'sanctum_starting_shield' AND handled = 'none';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('server_disciple_of_kitava_damage_taken_+%_final', 'number', 'code', 'upstream/main (PR #1811 / #1835)');
UPDATE fx_stats SET handled = 'code', ref = 'upstream/main (PR #1811 / #1835)', why = NULL, fit = NULL WHERE stat = 'server_disciple_of_kitava_damage_taken_+%_final' AND handled = 'none';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('server_natures_patience_damage_taken_+%_final', 'number', 'code', 'upstream/main (PR #1811 / #1835)');
UPDATE fx_stats SET handled = 'code', ref = 'upstream/main (PR #1811 / #1835)', why = NULL, fit = NULL WHERE stat = 'server_natures_patience_damage_taken_+%_final' AND handled = 'none';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('server_veterans_awareness_damage_taken_+%_final', 'number', 'code', 'upstream/main (PR #1811 / #1835)');
UPDATE fx_stats SET handled = 'code', ref = 'upstream/main (PR #1811 / #1835)', why = NULL, fit = NULL WHERE stat = 'server_veterans_awareness_damage_taken_+%_final' AND handled = 'none';
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES ('your_travel_skills_are_disabled', 'number', 'code', 'upstream/main (PR #1811 / #1835)');
UPDATE fx_stats SET handled = 'code', ref = 'upstream/main (PR #1811 / #1835)', why = NULL, fit = NULL WHERE stat = 'your_travel_skills_are_disabled' AND handled = 'none';

-- Seed the remaining 123 already-implemented Passive Mastery stats into fx_stats so PassiveSkillMasteryEffects reaches 354/354 in fx_stats as well.
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES
  ('%_of_your_elemental_damage_cannot_be_reflected', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('%_of_your_physical_damage_cannot_be_reflected', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('X_to_armour_per_2_strength', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('accuracy_rating_+%_final_vs_enemies_in_close_range_from_mastery', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('accuracy_rating_+%_final_vs_unique_enemies_from_mastery', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('accuracy_rating_against_marked_enemies_+%_final_from_mastery', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('additional_dexterity_per_allocated_mastery', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('additional_intelligence_per_allocated_mastery', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('additional_maximum_all_elemental_resistances_%_if_all_equipment_grants_armour', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('additional_maximum_all_elemental_resistances_%_with_reserved_life_and_mana', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('additional_off_hand_critical_strike_chance_while_dual_wielding', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('additional_strength_per_allocated_mastery', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('additional_stun_threshold_based_on_%_of_energy_shield', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('additive_armour_modifiers_apply_to_energy_shield_recharge_rate_at_%_value', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('additive_spell_damage_modifiers_apply_to_attack_damage_at_%_value_while_wielding_wand', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('aggravate_bleeding_on_attack_stun_chance_%', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('apply_maximum_wither_stacks_%_chance_when_you_apply_withered', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('armour_+%_per_second_while_stationary_up_to_100', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('armour_and_energy_shield_+%_from_body_armour_if_gloves_helmet_boots_have_armour_and_energy_shield', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('armour_from_gloves_and_boots_+%', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('arrow_speed_additive_modifiers_also_apply_to_bow_damage', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('avoid_blind_%', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('axe_mastery_hit_and_ailment_damage_+%_final_vs_enemies_on_low_life', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('banner_affected_enemies_damage_taken_+%', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('banner_affected_enemies_maimed', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('banner_gain_X_resources_on_warcry', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('banner_recover_X%_life_when_placed_per_5_resources', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('banner_remove_random_ailment_when_placed_with_X_resources', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('base_skill_cost_life_instead_of_mana_%', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('bleeding_dot_multiplier_+_per_endurance_charge', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('blink_and_mirror_arrow_cooldown_speed_+%', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('block_and_stun_+%_recovery_per_fortification', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('body_armour_evasion_rating_+%', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('cannot_be_stunned_by_hits_of_only_physical_damage', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('chance_to_block_attack_damage_per_5%_chance_to_block_on_equipped_shield_+%', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('chance_to_defend_with_150%_armour_%_per_5%_missing_energy_shield', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('chance_to_gain_3_additional_exerted_attacks_%', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('chance_to_ignite_freeze_shock_and_poison_+%_vs_cursed_enemies', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('chill_minimum_slow_%_from_mastery', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('claw_damage_against_enemies_on_low_life_+%', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('cold_damage_over_time_multiplier_+_per_4%_overcapped_cold_resistance', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('consume_all_impales_remaining_hits_on_hit_%_chance', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('critical_strike_chance_+%_vs_enemies_with_lightning_exposure', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('critical_strike_multiplier_+_vs_stunned_enemies', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('critical_strike_multiplier_+_vs_unique_enemies', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('critical_strikes_do_not_always_ignite', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('critical_support_gem_level_+', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('cruelty_effect_+%', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('damage_+%_per_your_aura_or_herald_skill_affecting_you', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('damage_+%_to_rare_and_unique_enemies', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('damage_+%_while_wielding_two_different_weapon_types', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('dexterity_accuracy_bonus_grants_accuracy_rating_+3_per_dexterity_instead', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('dual_wield_inherent_attack_speed_is_doubled_while_dual_wielding_claws', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('duration_of_ailments_on_self_+%_per_fortification', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('elemental_resistance_cannot_be_lowered_by_curses', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('enemies_extra_damage_rolls_with_lightning_damage_while_you_are_shocked', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('enemies_near_marked_enemy_are_blinded', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('energy_shield_from_helmet_+%', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('evasion_rating_+%_per_10_intelligence', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('final_repeat_of_spells_area_of_effect_+%', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('full_life_threshold_%_override', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('gain_accuracy_rating_equal_to_intelligence', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('gain_no_inherent_evasion_rating_+%_from_dexterity', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('gain_phasing_if_suppressed_spell_recently', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('gain_wand_accuracy_rating_equal_to_intelligence', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('hit_damage_+%_vs_ignited_enemies', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('impale_effect_+%_for_impales_inflicted_on_non_impaled_enemies', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('impale_hits_ignore_enemy_monster_physical_damage_reduction_%_chance', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('increased_critical_strike_chance_buff_for_x_milliseconds_on_placing_a_totem', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('knockback_on_crit_with_projectile_damage', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('leech_mastery_hit_damage_+%_final_vs_leech_immune', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('life_gained_on_kill_per_wither_stack_on_slain_enemy_%', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('life_leech_%_is_instant_per_equipped_claw', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('life_mastery_count_maximum_life_+%_final', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('life_regeneration_%_per_minute_if_detonated_mine_recently', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('life_regeneration_per_minute_per_1%_uncapped_fire_damage_resistance', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('link_grace_period_8_second_override', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('low_life_threshold_%_override', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('marked_enemies_cannot_deal_critical_strikes', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('mastery_chance_to_evade_melee_attacks_+%_final', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('max_steel_ammo', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('maximum_leech_rate_+%', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('maximum_physical_attack_damage_+%_final', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('minions_accuracy_is_equal_to_yours', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('minions_penetrate_elemental_resistances_%_vs_cursed_enemies', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('nearby_enemies_are_intimidated_while_you_have_rage', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('nightblade_elusive_grants_critical_strike_multiplier_+_to_supported_skills', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('no_inherent_chance_to_block_while_dual_wielding', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('non_cursed_enemies_you_curse_are_blinded_for_4_seconds', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('passive_mastery_chaos_damage_+%_final_against_enemies_with_energy_shield', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('passive_mastery_damage_taken_over_time_+%_final', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('passive_mastery_hit_ailment_damage_+%_final_vs_enemies_with_5+_poisons', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('passive_mastery_less_projectile_speed_+%_final', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('passive_mastery_less_skill_effect_duration_+%_final', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('passive_mastery_more_projectile_speed_+%_final', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('passive_mastery_more_skill_effect_duration_+%_final', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('passive_mastery_physical_damage_taken_+%_final_while_on_full_energy_shield', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('passive_mastery_shock_proliferation_radius', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('passive_mastery_stun_duration_+%_final_with_two_hand_weapon', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('plague_bearer_maximum_stored_poison_damage_+%', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('projectile_damage_+%_per_16_dexterity', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('projectile_speed_+%_with_daggers', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('recoup_life_effects_apply_over_3_seconds_instead', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('recover_%_energy_shield_when_you_block_spell_damage_while_wielding_a_staff', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('recover_%_life_when_you_block_attack_damage_while_wielding_a_staff', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('recover_%_maximum_life_on_killing_poisoned_enemy', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('recover_%_maximum_life_when_cursing_non_cursed_enemy', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('recover_%_maximum_mana_when_cursing_non_cursed_enemy', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('regenerate_energy_shield_equal_to_%_evasion_rating_over_1_second_every_4_seconds', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('remove_all_damaging_ailments_on_warcry', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('restore_life_on_warcry_%', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('retaliation_skills_all_ailment_duration_+%', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('ruthless_hits_intimidate_enemies_for_4_seconds', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('skills_supported_by_nightblade_have_elusive_effect_+%', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('spell_block_%_per_5_attack_block', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('spell_suppression_chance_is_lucky', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('stun_duration_on_critical_strike_+%', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('stun_threshold_+%_per_rage', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('totem_physical_attack_damage_leeched_as_life_to_you_permyriad', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('trigger_detonate_mines_while_moving', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('wand_attacks_fire_an_additional_projectile', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('warcries_debilitate_enemies_for_1_second', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)'),
  ('warcries_have_minimum_10_power', 'number', 'code', 'MasteryMechanics/Game/Gateway (pre-Wave 12)');
