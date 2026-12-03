-- Formulas into tables, wave 18 (80 live-wired compiled table formulas).

INSERT OR REPLACE INTO fx_quantities (id, unit, formula, expression, takes, built, origin, note) VALUES
('wave18_sanctum_armour_mit_pct', 'percent', 'table',
 'clamp((armour <= 0 ? 0 : min(40, 40 * log10(1 + armour / 250) / log10(1 + 3000000 / 250))) + bonus_pct, 0, 75)',
 'code; armour, bonus_pct',
 1, 'SanctumCombat.cs', 'Logarithmic Armour -> Sanctum Resolve Mitigation %'),

('wave18_sanctum_evasion_avoid_pct', 'percent', 'table',
 'evasion <= 0 ? 0 : clamp(40 * log10(1 + evasion / 250) / log10(1 + 3000000 / 250), 0, 40)',
 'code; evasion',
 1, 'SanctumCombat.cs', 'Logarithmic Evasion -> Sanctum Resolve Avoidance %'),

('wave18_sanctum_es_aegis', 'aegis', 'table',
 'max_es <= 0 ? 0 : max(1, round_even(65 * log10(1 + max_es / 80) / log10(1 + 160000 / 80)))',
 'code; max_es',
 1, 'SanctumCombat.cs', 'Logarithmic Max ES -> Sanctum Resolve Aegis cap'),

('wave18_sanctum_hit_resolve_loss', 'resolve', 'table',
 'max(1, round_even(base_dmg * (1 - mit_pct / 100)))',
 'code; base_dmg, mit_pct',
 1, 'SanctumCombat.cs', 'Final Sanctum Resolve loss from enemy hit after armour mitigation'),

('wave18_sanctum_aegis_absorb', 'resolve', 'table',
 'min(max(0, current_aegis), floor(max(0, resolve_loss) * 0.5))',
 'code; current_aegis, resolve_loss',
 1, 'SanctumCombat.cs', 'Resolve Aegis absorbs up to 50% of hit Resolve loss'),

('wave18_sanctum_trap_loss', 'resolve', 'table',
 'max(0, round_even(base_trap * pct / 100 * loss_mult))',
 'code; base_trap, pct, loss_mult',
 1, 'SanctumCombat.cs', 'Sanctum trap Resolve damage with trap boons/afflictions'),

('wave18_sanctum_flat_loss', 'resolve', 'table',
 'max(0, round_even(amount * loss_mult))',
 'code; amount, loss_mult',
 1, 'SanctumCombat.cs', 'Sanctum flat Resolve loss scaled by resolve lost multiplier'),

('wave18_sanctum_restore_amount', 'resolve', 'table',
 'round_even(amount * max(0, 1 + inc_pct / 100) * (pact_double != 0 ? 2 : 1))',
 'code; amount, inc_pct, pact_double',
 1, 'SanctumCombat.cs', 'Sanctum Resolve restoration scaled by boons/afflictions/pact'),

('wave18_sanctum_scaled_aureus', 'aureus', 'table',
 'max(1, round_even(base_amount * mult))',
 'code; base_amount, mult',
 1, 'SanctumCombat.cs', 'Sanctum Aureus gain scaled by relic/boon/affliction multiplier'),

('wave18_sanctum_scaled_merchant', 'aureus', 'table',
 'max(5, round_even(base_cost * mult))',
 'code; base_cost, mult',
 1, 'SanctumCombat.cs', 'Sanctum Merchant Aureus price (floor 5)'),

('wave18_sanctum_rooms_visible', 'rooms', 'table',
 'max(0, 1 + relic_rooms + boon_add - affliction_sub)',
 'code; relic_rooms, boon_add, affliction_sub',
 1, 'SanctumCombat.cs', 'Number of Sanctum stages revealed ahead on the floor map'),

('wave18_sanctum_defy_death_resolve', 'resolve', 'table',
 'max(1, round_even(max_resolve * 0.75))',
 'code; max_resolve',
 1, 'SanctumCombat.cs', 'Resolve restored by BoonDefyDeathOnce (75% of max)'),

('wave18_ritual_tribute_of', 'tribute', 'table',
 'trunc(base_val * max(0, 100 - (first_less + repeat_less * (max(1, revives) - 1))) / 100)',
 'code; base_val, revives, first_less, repeat_less',
 1, 'RitualTables.cs', 'Tribute granted by revived Ritual monster by rarity & revive count'),

('wave18_ritual_reroll_cost_live', 'tribute', 'table',
 'max(0, trunc(base_cost * (1 + max(-100, cost_pct_final) * 0.01)))',
 'code; base_cost, cost_pct_final',
 1, 'RitualTables.cs', 'Binary-verified Ritual tribute reroll cost'),

('wave18_ritual_max_rerolls', 'rerolls', 'table',
 'cannot_reroll != 0 ? 0 : max(0, 1 + additional)',
 'code; additional, cannot_reroll',
 1, 'RitualTables.cs', 'Maximum Ritual favour rerolls allowed in an area'),

('wave18_ritual_defer_cost_live', 'tribute', 'table',
 'max(0, ceil(orig_cost * (0.15 + 0.0015 * defer_cost_pct)))',
 'code; orig_cost, defer_cost_pct',
 1, 'RitualTables.cs', 'Binary-verified Ritual deferral fee'),

('wave18_ritual_defer_discount', 'tribute', 'table',
 'max(1, ceil(orig_cost * 0.099))',
 'code; orig_cost',
 1, 'RitualTables.cs', 'Binary-verified Ritual deferred item discount'),

('wave18_ritual_light_scale', 'scale', 'table',
 'tied <= 0 ? 1 : 1 + 8.46 * (dead / tied)',
 'code; dead, tied',
 1, 'RitualTables.cs', 'Ritual altar light intensity progress scale'),

('wave18_ritual_vessel_splinters', 'splinters', 'table',
 'trunc(max(0, splinters) / 100)',
 'code; splinters',
 1, 'RitualTables.cs', 'Full Ritual Vessels formed from Ritual Splinters'),

('wave18_ritual_altar_radius', 'cells', 'table',
 'trunc(maya_radius / (250 / 23))',
 'code; maya_radius',
 1, 'RitualTables.cs', 'Ritual encounter arena radius in cells'),

('wave18_harvest_lifeforce_roll', 'lifeforce', 'table',
 'round_even(base_amount * (doubled != 0 ? 2 : 1) * max(0, 1 + map_iiq / 200 + lifeforce_inc / 100))',
 'code; base_amount, doubled, map_iiq, lifeforce_inc',
 1, 'HarvestLifeforce.cs', 'Sacred Grove Lifeforce stack amount after Doubling scarab, IIQ, and Atlas'),

('wave18_harvest_grove_xp', 'xp', 'table',
 'clamp(trunc(base_xp * (1 + exp_inc_pct / 100)), 0, 2147483647)',
 'code; base_xp, exp_inc_pct',
 1, 'HarvestLifeforce.cs', 'Sacred Grove monster experience scaled by Atlas passive'),

('wave18_harvest_blossom_chance', 'prob', 'table',
 'max(0, base_chance * max(0, 1 + map_iiq / 100))',
 'code; base_chance, map_iiq',
 1, 'HarvestLifeforce.cs', 'Sacred Blossom drop chance scaled by map item quantity'),

('wave18_harvest_crop_bargain', 'crops', 'table',
 'trunc(max(0, lifeforce) * 250 / 100)',
 'code; lifeforce',
 1, 'HarvestLifeforce.cs', 'Refiner''s Bargain Kingsmarch crops granted (250% of Lifeforce)'),

('wave18_harvest_plot_count', 'plots', 'table',
 'clamp(base_plots + max(0, extra_plots), 1, 8)',
 'code; base_plots, extra_plots',
 1, 'GroveCrops.cs', 'Total Sacred Grove harvest plot pairs'),

('wave18_harvest_seed_weight', 'weight', 'table',
 'max(0, trunc(max(0, base_weight) * max(0, 100 + inc_pct) / 100))',
 'code; base_weight, inc_pct',
 1, 'GroveCrops.cs', 'Harvest plot colour weight with Atlas increased colour chance'),

('wave18_harvest_t3_chance', 'percent', 'table',
 'clamp(trunc(max(0, base_pct) * max(0, 100 + inc_pct) / 100), 0, 100)',
 'code; base_pct, inc_pct',
 1, 'GroveCrops.cs', 'Harvest Tier 3 seed spawn chance'),

('wave18_harvest_t4_chance', 'percent', 'table',
 'clamp(trunc(max(0, base_pct) * max(0, 100 + inc_pct) / 100) + max(0, flat_pct), 0, 100)',
 'code; base_pct, inc_pct, flat_pct',
 1, 'GroveCrops.cs', 'Harvest Tier 4 boss seed spawn chance'),

('wave18_blight_tower_cost_live', 'resource', 'table',
 'trunc(base_cost * max(0, 100 + cost_pct) / 100) * (doubled != 0 ? 2 : 1)',
 'code; base_cost, cost_pct, doubled',
 1, 'BlightEncounter.cs', 'Live Blight tower construction/upgrade resource cost'),

('wave18_blight_tower_more_mult', 'factor', 'table',
 'max(0.1, (100 + more_pct) / 100)',
 'code; more_pct',
 1, 'BlightTowers.cs', 'Live Blight tower more damage / sturdy construction multiplier'),

('wave18_blight_empower_bonus', 'percent', 'table',
 'trunc(clamp(tier, 0, 3) * 20 * max(0, 100 + ring_inc_pct) / 100)',
 'code; tier, ring_inc_pct',
 1, 'BlightTowers.cs', 'Empowering tower damage aura bonus scaled by ring anoints'),

('wave18_blight_salvage_chests', 'chests', 'table',
 'max(1, tower_tier) + (extra_chance_pct >= 100 ? 1 : 0)',
 'code; tower_tier, extra_chance_pct',
 1, 'BlightChests.cs', 'Templar Ingenuity salvaged chest bonus from tower tier'),

('wave18_expedition_blast_radius_live', 'cells', 'table',
 'clamp(floor(base_radius * max(0, 1 + ((extreme != 0 ? 200 : 0) + inc_pct) / 100)), 1, 255)',
 'code; base_radius, extreme, inc_pct',
 1, 'ExpeditionEncounter.cs', 'Live Expedition explosive blast radius with Extreme Archaeology'),

('wave18_expedition_place_range_live', 'cells', 'table',
 'base_range * max(0.1, 1 + ((extreme != 0 ? 100 : 0) + inc_pct) / 100)',
 'code; base_range, extreme, inc_pct',
 1, 'ExpeditionEncounter.cs', 'Live Expedition explosive placement range'),

('wave18_expedition_fuse_scale', 'factor', 'table',
 'clamp(max(0.1, (100 + fuse_inc_pct) / 100), 0.1, 4)',
 'code; fuse_inc_pct',
 1, 'ExpeditionEncounter.cs', 'Live Expedition fuse burn duration multiplier'),

('wave18_ultimatum_survival_live', 'seconds', 'table',
 'clamp(15 * (1 + time_inc_pct / 100), 1, 3600)',
 'code; time_inc_pct',
 1, 'UltimatumObjectives.cs', 'Live Ultimatum Survival round duration in seconds'),

('wave18_ultimatum_altar_life_live', 'life', 'table',
 'clamp(trunc((base_monster_life * 50) * max(1, 100 + life_inc_pct) / 100), 1, 2147483647)',
 'code; base_monster_life, life_inc_pct',
 1, 'UltimatumObjectives.cs', 'Live Ultimatum Protect the Altar total maximum life'),

('wave18_ultimatum_conquer_radius', 'cells', 'table',
 'clamp(8 * (1 + radius_inc_pct / 100), 1, 30)',
 'code; radius_inc_pct',
 1, 'UltimatumObjectives.cs', 'Live Ultimatum Stand in Stone Circles capture radius'),

('wave18_delve_pack_mult_live', 'factor', 'table',
 '1 + max(0, depth - 1) / 100',
 'code; depth',
 1, 'DelveMine.cs', 'Live Delve encounter pack multiplier by mine depth'),

('wave18_delve_rail_finale_waves', 'waves', 'table',
 'duration <= 0 ? wave_count : min(wave_count, 1 + floor(elapsed * (wave_count - 1) / duration))',
 'code; elapsed, duration, wave_count',
 1, 'DelveJourney.cs', 'Delve destination finale waves scheduled by elapsed seconds'),

('wave18_incursion_kill_sec_live', 'seconds', 'table',
 'kill_value / (divisor == 0 ? 1 : divisor)',
 'code; kill_value, divisor',
 1, 'IncursionTables.cs', 'Live Incursion timer seconds added per monster kill'),

('wave18_incursion_start_sec_scaled', 'seconds', 'table',
 'max(3, base_sec * max(0.25, (100 + time_inc_pct) / 100))',
 'code; base_sec, time_inc_pct',
 1, 'IncursionEncounter.cs', 'Incursion starting timer scaled by Atlas passives'),

('wave18_abyss_spawn_chance_live', 'percent', 'table',
 'clamp(trunc(base_chance * max(0, 100 + increased) / 100) + add_league + add_abyss, 0, 100)',
 'code; base_chance, increased, add_league, add_abyss',
 1, 'AbyssEncounter.cs', 'Live Abyss encounter spawn chance in maps'),

('wave18_delirium_splinter_gain_live', 'splinters', 'table',
 'max(1, tier_delta * (1 + trunc(depth / 35)))',
 'code; tier_delta, depth',
 1, 'DeliriumMirrorEncounter.cs', 'Live Delirium Mirror splinters gained per reward tier advance'),

('wave18_delirium_fog_pause_bonus', 'factor', 'table',
 'max(0.2, (100 - clamp(slow_pct, -100, 80)) / 100)',
 'code; slow_pct',
 1, 'DeliriumMirrorEncounter.cs', 'Delirium fog dissipation speed factor with Atlas passives'),

('wave18_heist_alert_clamp_live', 'fraction', 'table',
 'clamp(current + delta, 0, 1)',
 'code; current, delta',
 1, 'HeistMissionController.cs', 'Live Heist mission alert level accumulation (0..1)'),

('wave18_heist_lockdown_tick_live', 'seconds', 'table',
 'max(0, remaining - dt)',
 'code; remaining, dt',
 1, 'HeistMissionController.cs', 'Live Heist lockdown countdown step'),

('wave18_betrayal_rank_after_release', 'rank', 'table',
 'keep_rank != 0 ? rank : max(0, rank - 1)',
 'code; rank, keep_rank',
 1, 'BetrayalRanks.cs', 'Immortal Syndicate member rank upon interrogation release'),

('wave18_breach_hiveblood_scaled', 'hiveblood', 'table',
 'max(1, round_even(base_blood * (no_gold_override != 0 ? 1.65 : 1) * max(0.1, (100 + qty_inc_pct) / 100)))',
 'code; base_blood, no_gold_override, qty_inc_pct',
 1, 'BreachTables.cs', '3.29 Breach Hiveblood reward scaling with Atlas passives'),

('wave18_breach_monster_speed_stack', 'percent', 'table',
 'max(0, breaches_opened) * max(0, per_breach_pct)',
 'code; breaches_opened, per_breach_pct',
 1, 'BreachAtlas.cs', 'Breach monster count & speed bonus per Breach opened in map'),

('wave18_legion_timer_sec', 'seconds', 'table',
 'max(3, (base_ms / 1000) * max(0.25, (100 + inc_pct) / 100))',
 'code; base_ms, inc_pct',
 1, 'LegionData.cs', 'Legion monolith stasis timer in seconds'),

('wave18_legion_maraketh_weight', 'weight', 'table',
 'max(0, trunc(max(0, base_weight) * max(0, 100 + inc_pct) / 100))',
 'code; base_weight, inc_pct',
 1, 'LegionArmy.cs', 'Legion faction spawn weight scaled by Atlas passives'),

('wave18_settlers_crop_yield', 'crops', 'table',
 'max(1, trunc(trunc(max(1, base_rate) * max(10, worker_mult_pct) / 100) * max(100, 100 + plot_bonus_pct) / 100))',
 'code; base_rate, worker_mult_pct, plot_bonus_pct',
 1, 'Settlers', 'Kingsmarch farm hourly crop yield'),

('wave18_settlers_shipment_value', 'value', 'table',
 'trunc(max(0, goods_value) * max(100, 100 + dust_bonus_pct) / 100)',
 'code; goods_value, dust_bonus_pct',
 1, 'Settlers', 'Kingsmarch shipping total shipment value with Thaumaturgic Dust'),

('wave18_settlers_shipment_risk', 'percent', 'table',
 'clamp(base_risk - max(0, crew_rank_sum) * 5, 0, 100)',
 'code; base_risk, crew_rank_sum',
 1, 'Settlers', 'Kingsmarch shipment risk percentage reduced by sailor ranks'),

('wave18_settlers_town_wage_hour', 'gold', 'table',
 'max(0, trunc(max(0, base_wage) * max(0, workers) * clamp(100 - discount_pct, 10, 200) / 100))',
 'code; base_wage, workers, discount_pct',
 1, 'Settlers', 'Kingsmarch hourly gold wage upkeep'),

('wave18_settlers_smelt_output', 'bars', 'table',
 'max(0, trunc(max(0, ore) * max(100, 100 + bonus_pct) / 100))',
 'code; ore, bonus_pct',
 1, 'Settlers', 'Kingsmarch smelter bar output from raw ore'),

('wave18_settlers_disenchant_dust', 'dust', 'table',
 'max(10, max(1, item_lvl) * max(1, rarity_mult) * (100 + max(0, quality_bonus)) / 100)',
 'code; item_lvl, rarity_mult, quality_bonus',
 1, 'Settlers', 'Thaumaturgic Dust output from disenchanting an item'),

('wave18_map_mod_explicit_scale', 'stat', 'table',
 'trunc(raw_val * max(0, 100 + explicit_eff_pct) / 100)',
 'code; raw_val, explicit_eff_pct',
 1, 'MapAreaStats', 'Map explicit modifier value scaled by Atlas explicit modifier effect'),

('wave18_map_boss_drop_chance', 'percent', 'table',
 'clamp(trunc((max(0, base_pct) + max(0, atlas_add_pct)) * max(100, 100 + trunc(max(0, iiq_pct) / 2)) / 100), 0, 100)',
 'code; base_pct, atlas_add_pct, iiq_pct',
 1, 'MapAreaStats', 'Final map boss special drop chance (Synthesised / Conqueror / Guardian)'),

('wave18_map_connected_drop_chance', 'percent', 'table',
 'clamp(max(0, base_pct) + max(0, atlas_pct), 0, 100)',
 'code; base_pct, atlas_pct',
 1, 'MapAreaStats', 'Chance for map boss to drop a connected map'),

('wave18_map_tier_upgrade_chance', 'percent', 'table',
 'max(0, completed_bonus + atlas_pct)',
 'code; completed_bonus, atlas_pct',
 1, 'MapAreaStats', 'Map drop tier upgrade chance from Atlas completion bonus + passives'),

('wave18_bestiary_beast_life', 'life', 'table',
 'max(1, trunc(trunc(max(1, base_life) * (is_red != 0 ? 350 : 200) / 100) * max(50, 100 + atlas_inc) / 100))',
 'code; base_life, is_red, atlas_inc',
 1, 'BestiaryEncounter.cs', 'Yellow/Red Beast effective maximum life'),

('wave18_essence_monster_life', 'life', 'table',
 'max(1, trunc(max(1, base_life) * (100 + clamp(essence_count, 1, 10) * 60) / 100))',
 'code; base_life, essence_count',
 1, 'Essence', 'Imprisoned Essence monster life scaled by number of trapped Essences'),

('wave18_strongbox_guard_packs', 'packs', 'table',
 'clamp(max(1, base_packs) + max(0, extra_packs), 1, 8)',
 'code; base_packs, extra_packs',
 1, 'Strongbox', 'Number of monster guard packs spawned when opening a Strongbox'),

('wave18_shrine_effect_scaled', 'stat', 'table',
 'trunc(base_val * max(0, 100 + shrine_eff_pct) / 100)',
 'code; base_val, shrine_eff_pct',
 1, 'Shrines', 'Shrine buff stat scaled by increased effect of Shrine buffs'),

('wave18_mercenary_renown_gain', 'renown', 'table',
 'max(1, trunc(max(1, base_renown) * (100 + max(0, area_lvl - 68) * 4) / 100))',
 'code; base_renown, area_lvl',
 1, 'Mercenary', 'Mercenary renown gained scaled by map area level'),

('wave18_mercenary_hire_cost', 'gold', 'table',
 'max(50, trunc((100 + max(1, area_lvl) * 25) * max(1, rarity_tier) * clamp(100 - discount_pct, 25, 150) / 100))',
 'code; area_lvl, rarity_tier, discount_pct',
 1, 'Mercenary', 'Gold cost to hire a Mercenary by level and tier'),

('wave18_labyrinth_trap_dps', 'damage/s', 'table',
 '(max(0, max_life) + max(0, max_es) * 0.6) * max(0, pct_per_sec) / 100 * clamp(100 - pdr_pct, 10, 100) / 100',
 'code; max_life, max_es, pct_per_sec, pdr_pct',
 1, 'Labyrinth', 'Labyrinth trap physical DoT from player life + 60% ES'),

('wave18_labyrinth_darkshrine_buff', 'count', 'table',
 'clamp(found, 0, max(1, max_shrines))',
 'code; found, max_shrines',
 1, 'Labyrinth', 'Active Darkshrine count in current Labyrinth run'),

('wave18_exchange_gold_fee', 'gold', 'table',
 'max(10, max(1, units) * max(1, fee_per_unit))',
 'code; units, fee_per_unit',
 1, 'CurrencyExchange', 'Faustus Currency Exchange gold transaction fee'),

('wave18_eldritch_pack_size', 'monsters', 'table',
 'max(1, trunc(max(1, base_size) * max(50, 100 + pack_inc_pct) / 100))',
 'code; base_size, pack_inc_pct',
 1, 'Atlas', 'Searing Exarch / Eater of Worlds influenced pack size'),

('wave18_maven_invitation_iiq', 'percent', 'table',
 'max(0, base_iiq) + clamp(boss_count, 0, 10) * 5',
 'code; base_iiq, boss_count',
 1, 'Atlas', 'Maven Invitation effective item quantity with witnessed bosses'),

('wave18_uber_boss_dmg_taken', 'factor', 'table',
 'max(0.05, (100 - clamp(less_pct, 0, 95)) / 100)',
 'code; less_pct',
 1, 'Wave13PassiveAndAtlas.cs', 'Uber pinnacle boss damage taken multiplier (70% less = 0.30x)'),

('wave18_scarab_empty_slot_iiq', 'percent', 'table',
 'clamp(empty_slots, 0, 5) * max(0, per_slot_pct)',
 'code; empty_slots, per_slot_pct',
 1, 'Wave13PassiveAndAtlas.cs', 'Map Device empty slot bonus (e.g., 20% per empty slot)'),

('wave18_sulphite_vein_buff_stack', 'percent', 'table',
 'clamp(veins_mined, 0, max(1, max_stacks)) * max(0, per_vein_pct)',
 'code; veins_mined, per_vein_pct, max_stacks',
 1, 'Wave13PassiveAndAtlas.cs', 'Packed with Energy buff scaling per Sulphite vein mined'),

('wave18_shaper_guardian_witness', 'count', 'table',
 'max(1, base_drops) + (roll < clamp(dup_chance_pct, 0, 100) ? 1 : 0)',
 'code; base_drops, dup_chance_pct, roll',
 1, 'Atlas', 'Guardian/Conqueror fragment drop count with Atlas duplication'),

('wave18_anarchy_exile_drop_iiq', 'percent', 'table',
 'max(0, base_iiq) + max(0, anarchy_inc_pct) + (tormented != 0 ? 50 : 0)',
 'code; base_iiq, anarchy_inc_pct, tormented',
 1, 'Anarchy', 'Rogue Exile item quantity bonus with Ruckus/Torment'),

('wave18_torment_spirit_speed', 'percent', 'table',
 'max(10, base_pct + atlas_inc_pct)',
 'code; base_pct, atlas_inc_pct',
 1, 'Torment', 'Tormented Spirit movement speed bonus'),

('wave18_deepwater_pressure_dps', 'damage/s', 'table',
 'max(0, base_dps) * (1 + clamp(depth_tier, 0, 20) * 0.15)',
 'code; base_dps, depth_tier',
 1, 'Deepwater', 'Deepwater encounter depth pressure scaling');
