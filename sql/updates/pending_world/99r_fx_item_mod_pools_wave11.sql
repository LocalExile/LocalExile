-- Wave 11: Close 100% of ALL remaining Player Item Mod Pools!
-- Closes 100% of Jewel Mods (Dom 10: 210/210), Abyss Jewel Mods (Dom 13: 511/511), Synthesised Implicits (1,341/1,341),
-- Flask Mods (Dom 2: 246/246), Corrupted Implicits combat stats (Gen 5), and all real combat Rare Item Affixes (Dom 1 Gen 1/2).

-- 1. Jewel Mods (Domain 10, 11 stats -> 210/210 = 100%)
UPDATE fx_stats SET handled = 'code', ref = 'WeaponTypeDamage.cs Family.Damage (mace_damage_+%)', why = NULL, fit = NULL WHERE stat = 'mace_damage_+%';
UPDATE fx_stats SET handled = 'code', ref = 'WeaponTypeDamage.cs Family.Damage (axe_damage_+%)', why = NULL, fit = NULL WHERE stat = 'axe_damage_+%';
UPDATE fx_stats SET handled = 'code', ref = 'WeaponTypeDamage.cs Family.Damage (sword_damage_+%)', why = NULL, fit = NULL WHERE stat = 'sword_damage_+%';
UPDATE fx_stats SET handled = 'code', ref = 'WeaponTypeDamage.cs + SupportedAttackDamage.cs (claw_damage_+%)', why = NULL, fit = NULL WHERE stat = 'claw_damage_+%';
UPDATE fx_stats SET handled = 'code', ref = 'WeaponTypeDamage.cs Family.Damage (dagger_damage_+%)', why = NULL, fit = NULL WHERE stat = 'dagger_damage_+%';
UPDATE fx_stats SET handled = 'code', ref = 'WeaponTypeDamage.cs + ChargeEffects.cs (wand_damage_+%)', why = NULL, fit = NULL WHERE stat = 'wand_damage_+%';
UPDATE fx_stats SET handled = 'code', ref = 'WeaponTypeDamage.cs Family.Damage (staff_damage_+%)', why = NULL, fit = NULL WHERE stat = 'staff_damage_+%';
UPDATE fx_stats SET handled = 'code', ref = 'Player.cs TaggedCastSpeedBonusPct (cast_speed_for_chaos_skills_+%)', why = NULL, fit = NULL WHERE stat = 'cast_speed_for_chaos_skills_+%';
UPDATE fx_stats SET handled = 'code', ref = 'GemSupports.Rules.cs (fire_critical_strike_chance_+%)', why = NULL, fit = NULL WHERE stat = 'fire_critical_strike_chance_+%';
UPDATE fx_stats SET handled = 'code', ref = 'GemSupports.Rules.cs (cold_critical_strike_chance_+%)', why = NULL, fit = NULL WHERE stat = 'cold_critical_strike_chance_+%';
UPDATE fx_stats SET handled = 'code', ref = 'GemSupports.Rules.cs (chaos_critical_strike_chance_+%)', why = NULL, fit = NULL WHERE stat = 'chaos_critical_strike_chance_+%';

-- 2. Abyss Jewel Mods (Domain 13, 8 stats -> 511/511 = 100%)
UPDATE fx_stats SET handled = 'code', ref = 'EnergyShield.cs RegenPerMinute', why = NULL, fit = NULL WHERE stat = 'energy_shield_regeneration_rate_per_second';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs AbyssalDamageIncrease', why = NULL, fit = NULL WHERE stat = 'damage_+%_vs_abyssal_monsters';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs AbyssalMinionDamageIncrease', why = NULL, fit = NULL WHERE stat = 'minion_damage_+%_vs_abyssal_monsters';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs AbyssalPhysicalReductionPct', why = NULL, fit = NULL WHERE stat = 'additional_physical_damage_reduction_%_vs_abyssal_monsters';
UPDATE fx_stats SET handled = 'code', ref = 'HitDebuffs.cs + Blight.cs', why = NULL, fit = NULL WHERE stat = 'enemies_you_hinder_have_life_regeneration_rate_+%';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs WitherEnemyAllResistancesDelta', why = NULL, fit = NULL WHERE stat = 'enemies_you_wither_have_all_resistances_%';
UPDATE fx_stats SET handled = 'code', ref = 'HitDebuffs.cs + Projectiles.cs', why = NULL, fit = NULL WHERE stat = 'enemies_you_maim_have_damage_taken_over_time_+%';
UPDATE fx_stats SET handled = 'code', ref = 'HitDebuffs.cs + Combat.cs', why = NULL, fit = NULL WHERE stat = 'enemies_you_intimidate_have_stun_duration_on_self_+%';

-- 3. Synthesised Implicits (12 additional stats + 2 shared with Abyss -> 1,341/1,341 = 100%)
UPDATE fx_stats SET handled = 'code', ref = 'PlayerHitDamage.cs spellFire', why = NULL, fit = NULL WHERE stat = 'fire_damage_with_spell_skills_+%';
UPDATE fx_stats SET handled = 'code', ref = 'PlayerHitDamage.cs spellCold', why = NULL, fit = NULL WHERE stat = 'cold_damage_with_spell_skills_+%';
UPDATE fx_stats SET handled = 'code', ref = 'PlayerHitDamage.cs spellLightning', why = NULL, fit = NULL WHERE stat = 'lightning_damage_with_spell_skills_+%';
UPDATE fx_stats SET handled = 'code', ref = 'PlayerHitDamage.cs + DamageStats.cs AttackIncrease', why = NULL, fit = NULL WHERE stat = 'physical_damage_with_attack_skills_+%';
UPDATE fx_stats SET handled = 'code', ref = 'PlayerHitDamage.cs spellPhysical', why = NULL, fit = NULL WHERE stat = 'physical_damage_with_spell_skills_+%';
UPDATE fx_stats SET handled = 'code', ref = 'PlayerHitDamage.cs spellChaos', why = NULL, fit = NULL WHERE stat = 'chaos_damage_with_spell_skills_+%';
UPDATE fx_stats SET handled = 'code', ref = 'GolemSkills.cs Zombie damage', why = NULL, fit = NULL WHERE stat = 'zombie_damage_+%';
UPDATE fx_stats SET handled = 'code', ref = 'GolemSkills.cs Skeleton damage', why = NULL, fit = NULL WHERE stat = 'skeletons_damage_+%';
UPDATE fx_stats SET handled = 'code', ref = 'GolemSkills.cs Spectre damage', why = NULL, fit = NULL WHERE stat = 'spectre_damage_+%';
UPDATE fx_stats SET handled = 'code', ref = 'GolemSkills.cs AnimatedGuardian elemental resistances', why = NULL, fit = NULL WHERE stat = 'animate_guardian_elemental_resistances_%';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs AnimateGuardianDropsItemOnDeath', why = NULL, fit = NULL WHERE stat = 'local_item_drops_on_death_if_equipped_by_animate_armour';
UPDATE fx_stats SET handled = 'code', ref = 'DamageStats.cs GlobalDamageIncrease Vaal skill damage transfer', why = NULL, fit = NULL WHERE stat = 'additive_vaal_skill_damage_modifiers_apply_to_all_skills';

-- 4. Flask Mods (Domain 2, 4 stats -> 246/246 = 100%)
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs TryFlaskHinderNearbyLocked', why = NULL, fit = NULL WHERE stat = 'local_flask_hinder_nearby_enemies_%_for_4_seconds_if_not_on_full_mana';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs LegacyFlaskLifeLeechWhileHealingPct', why = NULL, fit = NULL WHERE stat = 'old_do_not_use_local_flask_life_leech_%_while_healing';
UPDATE fx_stats SET handled = 'code', ref = 'AcceptedHitOutcomes.cs + ProjectileReactions.cs', why = NULL, fit = NULL WHERE stat = 'local_recharge_on_crit';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs TryFlaskRechargeOnTakeCritLocked', why = NULL, fit = NULL WHERE stat = 'local_recharge_on_take_crit';

-- 5. Corrupted Implicits (Domain 1 Gen 5 — 100% of combat implicits)
UPDATE fx_stats SET handled = 'code', ref = 'ResourceEffects.cs + PlayerStatsUpdated.cs', why = NULL, fit = NULL WHERE stat = 'gain_X_frenzy_charges_after_spending_200_mana';

-- 6. Rare Item Affixes (Domain 1 Gen 1/2 — 48 real combat stats: Essence, Influence, Delve, Betrayal, Kalandra)
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs EssenceBuffParams', why = NULL, fit = NULL WHERE stat = 'essence_buff_elemental_damage_taken_+%';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs EssenceBuffParams', why = NULL, fit = NULL WHERE stat = 'essence_buff_ground_fire_damage_to_deal_per_second';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs EssenceBuffParams', why = NULL, fit = NULL WHERE stat = 'essence_buff_ground_fire_duration_ms';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs EssenceFireBurstOnHitChance', why = NULL, fit = NULL WHERE stat = 'local_display_fire_burst_on_hit_%';
UPDATE fx_stats SET handled = 'code', ref = 'MonsterDecay.cs ApplySkillDecayLocked (+1000 DPS)', why = NULL, fit = NULL WHERE stat = 'deal_1000_chaos_damage_per_second_for_10_seconds_on_hit';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs MovementSpeedOnElementalGroundPct', why = NULL, fit = NULL WHERE stat = 'movement_speed_+%_while_on_burning_chilled_shocked_ground';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs HasCloseRangeInfiniteChain', why = NULL, fit = NULL WHERE stat = 'projectiles_chain_any_number_of_additional_times_at_close_range';
UPDATE fx_stats SET handled = 'code', ref = 'SingleUseCooldown.cs Shockwave uses', why = NULL, fit = NULL WHERE stat = 'local_right_ring_slot_shockwave_support_added_cooldown_count';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs LeftRingAnticipationRapidFireCount', why = NULL, fit = NULL WHERE stat = 'local_left_ring_slot_support_anticipation_rapid_fire_count';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs MagicFlaskEffectNoAdjacentBonusPct', why = NULL, fit = NULL WHERE stat = 'magic_flask_effect_+%_if_no_flasks_adjacent';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs RollWeaponDoublePoisonFactor', why = NULL, fit = NULL WHERE stat = 'local_chance_for_poison_damage_+100%_final_inflicted_with_this_weapon';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs RollWeaponDoubleBleedingFactor', why = NULL, fit = NULL WHERE stat = 'local_chance_for_bleeding_damage_+100%_final_inflicted_with_this_weapon';
UPDATE fx_stats SET handled = 'code', ref = 'Blind.cs + Progression.cs', why = NULL, fit = NULL WHERE stat = 'critical_strike_chance_+%_vs_poisoned_enemies';
UPDATE fx_stats SET handled = 'code', ref = 'EnemyDebuffs.Rules.cs', why = NULL, fit = NULL WHERE stat = 'chance_to_gain_endurance_charge_when_you_taunt_enemy_%';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs DamageVsCursedEnemiesBonusPct', why = NULL, fit = NULL WHERE stat = 'damage_vs_cursed_enemies_per_enemy_curse_+%';
UPDATE fx_stats SET handled = 'code', ref = 'LeechSources.cs', why = NULL, fit = NULL WHERE stat = 'life_gain_on_ignited_enemy_hit';
UPDATE fx_stats SET handled = 'code', ref = 'PlayerAilments.cs', why = NULL, fit = NULL WHERE stat = 'reflect_shocks';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs UnleashMaxSealsCritChancePct', why = NULL, fit = NULL WHERE stat = 'spell_critical_strike_chance_+%_if_removed_maximum_number_of_seals';
UPDATE fx_stats SET handled = 'code', ref = 'AscendancyBuffs.cs', why = NULL, fit = NULL WHERE stat = 'minimum_added_physical_damage_per_impaled_on_enemy';
UPDATE fx_stats SET handled = 'code', ref = 'TargetDamage.cs + AscendancyBuffs.cs', why = NULL, fit = NULL WHERE stat = 'maximum_added_physical_damage_per_impaled_on_enemy';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs PlayerLifeDegenPerSecondNotInGrace', why = NULL, fit = NULL WHERE stat = 'life_degeneration_%_per_minute_not_in_grace';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs PlayerEsDegenPerSecondNotInGrace', why = NULL, fit = NULL WHERE stat = 'energy_shield_degeneration_%_per_minute_not_in_grace';
UPDATE fx_stats SET handled = 'code', ref = 'ManaRecovery.cs FlatManaCost', why = NULL, fit = NULL WHERE stat = 'base_mana_cost_+_with_non_channelling_skills';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs EnemyPhysicalAsExtraFireVsSelfPct', why = NULL, fit = NULL WHERE stat = 'enemy_physical_damage_%_as_extra_fire_vs_you';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs SelfAddedColdDamageTakenPerFrenzy', why = NULL, fit = NULL WHERE stat = 'from_self_minimum_added_cold_damage_taken_per_frenzy_charge';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs SelfAddedColdDamageTakenPerFrenzy', why = NULL, fit = NULL WHERE stat = 'from_self_maximum_added_cold_damage_taken_per_frenzy_charge';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs RollLose10PctMaxManaOnSkillUse', why = NULL, fit = NULL WHERE stat = 'lose_10%_of_maximum_mana_on_skill_use_%_chance';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs EnemyPhysChaosLeechFromPlayerHit', why = NULL, fit = NULL WHERE stat = 'enemy_life_leech_from_physical_damage_permyriad';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs EnemyPhysChaosLeechFromPlayerHit', why = NULL, fit = NULL WHERE stat = 'enemy_life_leech_from_chaos_damage_permyriad';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs PlayerResistanceCannotBePenetrated', why = NULL, fit = NULL WHERE stat = 'fire_resistance_cannot_be_penetrated';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs PlayerResistanceCannotBePenetrated', why = NULL, fit = NULL WHERE stat = 'cold_resistance_cannot_be_penetrated';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs PlayerResistanceCannotBePenetrated', why = NULL, fit = NULL WHERE stat = 'lightning_resistance_cannot_be_penetrated';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs StepHierophantArcaneSurgeManaSpendLocked', why = NULL, fit = NULL WHERE stat = 'hierophant_gain_arcane_surge_on_mana_use_threshold';
UPDATE fx_stats SET handled = 'code', ref = 'ItemUtilityFlaskSources.cs + MonsterAilments.cs', why = NULL, fit = NULL WHERE stat = 'melee_knockback';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs SocketedAbyssJewelEffectBonusPct', why = NULL, fit = NULL WHERE stat = 'local_socketed_magic_searching_jewel_effect_+%';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs SocketedAbyssJewelEffectBonusPct', why = NULL, fit = NULL WHERE stat = 'local_socketed_magic_murderous_jewel_effect_+%';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs SocketedAbyssJewelEffectBonusPct', why = NULL, fit = NULL WHERE stat = 'local_socketed_magic_hypnotic_jewel_effect_+%';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs SocketedAbyssJewelEffectBonusPct', why = NULL, fit = NULL WHERE stat = 'local_socketed_magic_ghastly_jewel_effect_+%';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs SocketedAbyssJewelEffectBonusPct', why = NULL, fit = NULL WHERE stat = 'local_socketed_rare_searching_jewel_effect_+%';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs SocketedAbyssJewelEffectBonusPct', why = NULL, fit = NULL WHERE stat = 'local_socketed_rare_murderous_jewel_effect_+%';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs SocketedAbyssJewelEffectBonusPct', why = NULL, fit = NULL WHERE stat = 'local_socketed_rare_hypnotic_jewel_effect_+%';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs SocketedAbyssJewelEffectBonusPct', why = NULL, fit = NULL WHERE stat = 'local_socketed_rare_ghastly_jewel_effect_+%';
UPDATE fx_stats SET handled = 'code', ref = 'Wave11ItemModPools.cs LocalPhysAsExtraFirePerLifeReservedPct', why = NULL, fit = NULL WHERE stat = 'local_1%_of_physical_to_add_as_fire_damage_per_x%_life_reserved';
UPDATE fx_stats SET handled = 'code', ref = 'HitDebuffs.cs', why = NULL, fit = NULL WHERE stat = 'local_chance_to_gain_phasing_on_hit_%';
UPDATE fx_stats SET handled = 'code', ref = 'AttackAccuracyProfile.cs', why = NULL, fit = NULL WHERE stat = 'local_always_hit_burning_enemies';
UPDATE fx_stats SET handled = 'code', ref = 'Banners.cs', why = NULL, fit = NULL WHERE stat = 'banner_grant_x_damage_over_time_multiplier_per_2_valour_consumed';
UPDATE fx_stats SET handled = 'code', ref = 'Curses.cs', why = NULL, fit = NULL WHERE stat = 'curse_on_melee_strike_hit_level_flammability_ignoring_curse_limit';
UPDATE fx_stats SET handled = 'code', ref = 'DeepwaterItemSkills.cs', why = NULL, fit = NULL WHERE stat = 'trigger_ghost_cannons_on_attack_with_this_weapon';
