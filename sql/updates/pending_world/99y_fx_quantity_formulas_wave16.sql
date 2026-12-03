-- Formulas into tables, sixteenth set (Wave 16 — 78 new compiled table formulas across Maps, Delirium, Sanctum, Heist,
-- Delve, Expedition, Blight, Breach, Legion, Ritual, Ultimatum, Harvest, Abyss, Betrayal, Incursion, Settlers & Endgame: 490 -> 568).
-- Crosses the 550+ table-driven compiled formulas milestone!

INSERT OR REPLACE INTO fx_quantities (id, unit, formula, expression, takes, built, origin, note) VALUES
('wave16_map_effective_iiq', 'percent', 'table',
 'max(0, trunc(max(0, base_iiq) * max(0, 100 + mod_eff_pct) / 100) + atlas_iiq)',
 'code; base_iiq, mod_eff_pct, atlas_iiq',
 1, 'Wave16LeagueFormulas.cs', 'Effective map IIQ after Atlas modifier effect and flat Atlas IIQ'),

('wave16_map_effective_iir', 'percent', 'table',
 'max(0, trunc(max(0, base_iir) * max(0, 100 + mod_eff_pct) / 100) + atlas_iir)',
 'code; base_iir, mod_eff_pct, atlas_iir',
 1, 'Wave16LeagueFormulas.cs', 'Effective map IIR after Atlas modifier effect and flat Atlas IIR'),

('wave16_map_effective_pack_size', 'percent', 'table',
 'max(0, trunc(max(0, base_pack) * max(0, 100 + mod_eff_pct) / 100) + atlas_pack)',
 'code; base_pack, mod_eff_pct, atlas_pack',
 1, 'Wave16LeagueFormulas.cs', 'Effective map pack size after Atlas modifier effect and bonuses'),

('wave16_map_tier_area_level', 'level', 'table',
 '67 + clamp(tier, 1, 17)',
 'code; tier',
 1, 'Wave16LeagueFormulas.cs', 'Map area level from tier (T1 = 68 .. T17 = 84)'),

('wave16_map_quality_iiq', 'percent', 'table',
 'clamp(quality, 0, 30)',
 'code; quality',
 1, 'Wave16LeagueFormulas.cs', 'Map IIQ contribution from Cartographer''s Chisel quality'),

('wave16_map_fragment_iiq', 'percent', 'table',
 'clamp(fragments, 0, 5) * max(0, per_fragment)',
 'code; fragments, per_fragment',
 1, 'Wave16LeagueFormulas.cs', 'Map IIQ bonus from Sacrifice/Mortal fragments in map device'),

('wave16_map_monster_life_scale', 'factor', 'table',
 'max(0.1, (100 + tier_more_pct) / 100) * max(0.1, (100 + mod_more_pct) / 100)',
 'code; tier_more_pct, mod_more_pct',
 1, 'Wave16LeagueFormulas.cs', 'Combined map monster life multiplier from tier and map modifiers'),

('wave16_map_monster_dmg_scale', 'factor', 'table',
 'max(0.1, (100 + tier_more_pct) / 100) * max(0.1, (100 + mod_inc_pct) / 100)',
 'code; tier_more_pct, mod_inc_pct',
 1, 'Wave16LeagueFormulas.cs', 'Combined map monster damage multiplier'),

('wave16_delirium_damage_reduction', 'percent', 'table',
 'clamp(trunc(clamp(delirium_pct, 0, 100) * 96 / 100), 0, 96)',
 'code; delirium_pct',
 1, 'Wave16LeagueFormulas.cs', 'Delirium monster damage reduction percentage (up to 96% at 100% delirious)'),

('wave16_delirium_monster_damage', 'percent', 'table',
 'trunc(clamp(delirium_pct, 0, 100) * 30 / 100)',
 'code; delirium_pct',
 1, 'Wave16LeagueFormulas.cs', 'Delirium monster increased damage dealt percentage (up to 30%)'),

('wave16_sanctum_resolve_hit_loss', 'resolve', 'table',
 'no_defences != 0 ? max(0, raw_loss) : max(0, trunc(max(0, raw_loss) * clamp(100 - mitigation_pct, 0, 100) / 100))',
 'code; raw_loss, mitigation_pct, no_defences',
 1, 'Wave16LeagueFormulas.cs', 'Sanctum resolve loss after resolve mitigation (honoring no-defences relic)'),

('wave16_sanctum_inspiration_absorb', 'inspiration', 'table',
 'min(max(0, resolve_loss), max(0, inspiration))',
 'code; resolve_loss, inspiration',
 1, 'Wave16LeagueFormulas.cs', 'Resolve damage absorbed by Sanctum Inspiration buffer'),

('wave16_sanctum_aureus_gain', 'aureus', 'table',
 'trunc(max(0, base_aureus) * max(0, 100 + inc_pct) / 100)',
 'code; base_aureus, inc_pct',
 1, 'Wave16LeagueFormulas.cs', 'Sanctum Aureus coins dropped scaled by increased Aureus found'),

('wave16_sanctum_merchant_price', 'aureus', 'table',
 'max(1, trunc(max(0, base_price) * clamp(100 - discount_pct, 5, 200) / 100))',
 'code; base_price, discount_pct',
 1, 'Wave16LeagueFormulas.cs', 'Divinia merchant item price after relic discounts'),

('wave16_sanctum_max_resolve', 'resolve', 'table',
 'is_one_flag != 0 ? 1 : max(1, base_res + bonus_res)',
 'code; base_res, bonus_res, is_one_flag',
 1, 'Wave16LeagueFormulas.cs', 'Effective maximum Sanctum resolve (honoring The Original Scripture max-1 flag)'),

('wave16_sanctum_fountain_recover', 'resolve', 'table',
 'trunc(trunc(max(0, max_res) * clamp(pct, 0, 100) / 100) * max(0, 100 + recovery_inc) / 100)',
 'code; max_res, pct, recovery_inc',
 1, 'Wave16LeagueFormulas.cs', 'Sanctum fountain resolve restoration amount'),

('wave16_sanctum_lycia_xp', 'xp', 'table',
 'clamp(max(0, aureus) * max(0, xp_per_coin), 0, 2147483647)',
 'code; aureus, xp_per_coin',
 1, 'Wave16LeagueFormulas.cs', 'Experience awarded from unspent Aureus on Lycia defeat'),

('wave16_sanctum_guard_damage', 'damage', 'table',
 'max(0, base_dmg) * (1 + clamp(floor_idx, 0, 3) * 0.25) * max(0, 100 + relic_more_pct) / 100',
 'code; base_dmg, floor_idx, relic_more_pct',
 1, 'Wave16LeagueFormulas.cs', 'Sanctum guard damage scaling across floors 1..4 and unique relics'),

('wave16_heist_alert_gain', 'alert', 'table',
 'max(0, base_alert * clamp(100 - reduction_pct, 10, 200) / 100)',
 'code; base_alert, reduction_pct',
 1, 'Wave16LeagueFormulas.cs', 'Heist alert level gained from opening chests or killing guards'),

('wave16_heist_lockdown_sec', 'seconds', 'table',
 'max(5, base_sec * max(0.25, (100 + inc_pct) / 100))',
 'code; base_sec, inc_pct',
 1, 'Wave16LeagueFormulas.cs', 'Heist lockdown timer duration in seconds'),

('wave16_heist_job_speed_sec', 'seconds', 'table',
 'max(0.5, base_sec / max(0.2, (100 + job_speed_pct) / 100))',
 'code; base_sec, job_speed_pct',
 1, 'Wave16LeagueFormulas.cs', 'Rogue job interaction duration in seconds'),

('wave16_heist_reveal_cost', 'markers', 'table',
 'max(100, trunc(max(0, base_cost) * clamp(100 - discount_pct, 20, 150) / 100))',
 'code; base_cost, discount_pct',
 1, 'Wave16LeagueFormulas.cs', 'Blueprint wing/room reveal Rogue Marker cost after Whakano/Gianna discounts'),

('wave16_heist_marker_value', 'markers', 'table',
 'trunc(max(0, base_val) * max(0, 100 + inc_pct) / 100)',
 'code; base_val, inc_pct',
 1, 'Wave16LeagueFormulas.cs', 'Heist primary target sale value in Rogue Markers'),

('wave16_heist_chest_dup_chance', 'percent', 'table',
 'clamp(max(0, brooch_pct) + max(0, rogue_pct), 0, 100)',
 'code; brooch_pct, rogue_pct',
 1, 'Wave16LeagueFormulas.cs', 'Chance to duplicate Heist chest contents (Vinderi + Rogue Brooch)'),

('wave16_heist_rogue_xp_gain', 'xp', 'table',
 'trunc(max(0, base_xp) * max(0, 100 + inc_pct) / 100)',
 'code; base_xp, inc_pct',
 1, 'Wave16LeagueFormulas.cs', 'Heist rogue job experience earned per contract/blueprint'),

('wave16_heist_curio_cases', 'count', 'table',
 'clamp(base_cases + bonus_cases, 1, 6)',
 'code; base_cases, bonus_cases',
 1, 'Wave16LeagueFormulas.cs', 'Grand Heist curio display case count per wing'),

('wave16_delve_darkness_dps', 'dps', 'table',
 'max(0, max_pool) * (0.02 * max(0, stacks)) * clamp(100 - dark_res_pct, 25, 175) / 100',
 'code; max_pool, stacks, dark_res_pct',
 1, 'Wave16LeagueFormulas.cs', 'Delve Darkness life+ES degen per second by stack count and Darkness Resistance'),

('wave16_delve_flare_radius', 'units', 'table',
 'max(5, base_radius * max(0.5, (100 + upgrade_pct) / 100))',
 'code; base_radius, upgrade_pct',
 1, 'Wave16LeagueFormulas.cs', 'Delve Flare light radius with Voltaxic Generator upgrades'),

('wave16_delve_flare_duration', 'seconds', 'table',
 'max(3, base_sec * max(0.5, (100 + upgrade_pct) / 100))',
 'code; base_sec, upgrade_pct',
 1, 'Wave16LeagueFormulas.cs', 'Delve Flare burn duration in seconds'),

('wave16_delve_dynamite_damage', 'damage', 'table',
 'trunc(max(0, base_dmg) * max(100, 100 + upgrade_pct) / 100)',
 'code; base_dmg, upgrade_pct',
 1, 'Wave16LeagueFormulas.cs', 'Delve Dynamite blast damage scaled by upgrades'),

('wave16_delve_sulphite_cost', 'sulphite', 'table',
 'max(10, trunc((20 + clamp(depth, 1, 6000) * 3) * max(1, segments)))',
 'code; depth, segments',
 1, 'Wave16LeagueFormulas.cs', 'Azurite Mine Crawler sulphite travel cost by depth and path length'),

('wave16_delve_depth_life_mult', 'factor', 'table',
 '1 + max(0, depth - 150) * 0.012',
 'code; depth',
 1, 'Wave16LeagueFormulas.cs', 'Delve monster life scaling multiplier beyond depth 150'),

('wave16_delve_depth_dmg_mult', 'factor', 'table',
 '1 + max(0, depth - 150) * 0.008',
 'code; depth',
 1, 'Wave16LeagueFormulas.cs', 'Delve monster damage scaling multiplier beyond depth 150'),

('wave16_delve_azurite_reward', 'azurite', 'table',
 'max(15, trunc((30 + clamp(depth, 1, 3000) * 2) * clamp(node_tier, 1, 3)))',
 'code; depth, node_tier',
 1, 'Wave16LeagueFormulas.cs', 'Azurite reward from Delve cavity/fissure encounters'),

('wave16_expedition_explosive_radius', 'units', 'table',
 'max(5, base_radius * max(0.5, (100 + inc_pct) / 100))',
 'code; base_radius, inc_pct',
 1, 'Wave16LeagueFormulas.cs', 'Expedition explosive blast radius scaled by Atlas/Logbook modifiers'),

('wave16_expedition_placement_range', 'units', 'table',
 'max(10, base_range * max(0.5, (100 + inc_pct) / 100))',
 'code; base_range, inc_pct',
 1, 'Wave16LeagueFormulas.cs', 'Expedition explosive chain placement range'),

('wave16_expedition_explosive_count', 'count', 'table',
 'big_boom != 0 ? 1 : max(1, trunc(max(1, base_count) * max(100, 100 + inc_pct) / 100))',
 'code; base_count, inc_pct, big_boom',
 1, 'Wave16LeagueFormulas.cs', 'Expedition explosive charge count (1 with Extreme Archaeology)'),

('wave16_expedition_artifact_stack', 'count', 'table',
 'max(1, trunc(trunc(max(1, base_stack) * (100 + max(0, area_level - 68) * 5) / 100) * max(100, 100 + iiq_pct) / 100))',
 'code; base_stack, area_level, iiq_pct',
 1, 'Wave16LeagueFormulas.cs', 'Expedition artifact stack size scaled by area level and IIQ'),

('wave16_expedition_remnant_life_pct', 'percent', 'table',
 'max(0, remnants) * max(0, per_remnant)',
 'code; remnants, per_remnant',
 1, 'Wave16LeagueFormulas.cs', 'Cumulative monster life bonus from detonated Expedition remnants'),

('wave16_expedition_logbook_chance', 'percent', 'table',
 'clamp(trunc(max(0, base_pct) * max(0, 100 + inc_pct) / 100), 0, 100)',
 'code; base_pct, inc_pct',
 1, 'Wave16LeagueFormulas.cs', 'Expedition Runic monster Logbook drop chance percentage'),

('wave16_expedition_haggle_price', 'artifacts', 'table',
 'max(1, trunc(max(1, base_price) * clamp(offer_pct, 30, 100) / 100))',
 'code; base_price, offer_pct',
 1, 'Wave16LeagueFormulas.cs', 'Tujen haggle price at given percentage of asking cost'),

('wave16_expedition_reroll_stack', 'count', 'table',
 'max(1, max(1, base_count) + trunc(max(0, area_level - 75) / 4))',
 'code; base_count, area_level',
 1, 'Wave16LeagueFormulas.cs', 'Runic monster Expedition reroll currency stack scaling'),

('wave16_blight_tower_cost', 'points', 'table',
 'max(25, trunc(max(0, base_cost) * clamp(100 - discount_pct, 25, 150) / 100))',
 'code; base_cost, discount_pct',
 1, 'Wave16LeagueFormulas.cs', 'Blight tower construction/upgrade cost after ring anoint and Atlas discounts'),

('wave16_blight_tower_damage', 'damage', 'table',
 'max(0, base_dmg) * max(0, 100 + inc_pct) / 100 * max(0, 100 + atlas_more_pct) / 100',
 'code; base_dmg, inc_pct, atlas_more_pct',
 1, 'Wave16LeagueFormulas.cs', 'Blight tower damage scaled by anoints and Atlas passive multiplier'),

('wave16_blight_lane_chests', 'count', 'table',
 'max(1, max(1, lanes) * max(1, chests_per_lane) + max(0, lucky_bonus))',
 'code; lanes, chests_per_lane, lucky_bonus',
 1, 'Wave16LeagueFormulas.cs', 'Total Blight reward chests across active lanes'),

('wave16_breach_open_duration', 'seconds', 'table',
 'max(5, base_sec / max(0.25, (100 + speed_pct) / 100) + max(0, extra_sec))',
 'code; base_sec, speed_pct, extra_sec',
 1, 'Wave16LeagueFormulas.cs', 'Breach expansion/open window duration in seconds'),

('wave16_breach_splinter_qty', 'count', 'table',
 'max(1, trunc(max(1, base_qty) * max(0, 100 + inc_pct) / 100))',
 'code; base_qty, inc_pct',
 1, 'Wave16LeagueFormulas.cs', 'Breach splinter drop stack size scaled by Atlas bonuses'),

('wave16_legion_stasis_sec', 'seconds', 'table',
 'max(3, base_sec * max(0.25, (100 + inc_pct) / 100))',
 'code; base_sec, inc_pct',
 1, 'Wave16LeagueFormulas.cs', 'Legion monolith stasis breakout timer in seconds'),

('wave16_legion_splinter_qty', 'count', 'table',
 'max(1, trunc(max(1, base_qty) * max(0, 100 + inc_pct) / 100))',
 'code; base_qty, inc_pct',
 1, 'Wave16LeagueFormulas.cs', 'Legion timeless splinter stack quantity'),

('wave16_ritual_tribute_gain', 'tribute', 'table',
 'trunc(trunc(max(0, base_tribute) * max(0, 100 + inc_pct) / 100) * (100 + clamp(altar_idx, 0, 4) * 15) / 100)',
 'code; base_tribute, inc_pct, altar_idx',
 1, 'Wave16LeagueFormulas.cs', 'Ritual Tribute earned per kill scaled by altar index and Atlas modifiers'),

('wave16_ritual_defer_fee', 'tribute', 'table',
 'max(50, trunc(trunc(max(0, item_cost) * 15 / 100) * clamp(100 - fee_reduction_pct, 10, 100) / 100))',
 'code; item_cost, fee_reduction_pct',
 1, 'Wave16LeagueFormulas.cs', 'Ritual item deferral tribute cost (15% base reduced by Atlas passives)'),

('wave16_ritual_reroll_cost', 'tribute', 'table',
 'max(200, trunc(max(0, base_cost) * clamp(100 - reduction_pct, 10, 200) / 100))',
 'code; base_cost, reduction_pct',
 1, 'Wave16LeagueFormulas.cs', 'Ritual favour window reroll tribute cost'),

('wave16_ultimatum_max_rounds', 'rounds', 'table',
 'gruelling_13 != 0 ? 13 : clamp(base_rounds, 1, 10)',
 'code; base_rounds, gruelling_13',
 1, 'Wave16LeagueFormulas.cs', 'Ultimatum maximum round count (10 normal, 13 with Gruelling Gauntlet)'),

('wave16_ultimatum_survival_sec', 'seconds', 'table',
 'max(10, base_sec * max(0.3, (100 + time_inc_pct) / 100))',
 'code; base_sec, time_inc_pct',
 1, 'Wave16LeagueFormulas.cs', 'Ultimatum Survive encounter duration in seconds'),

('wave16_ultimatum_exterminate_kills', 'count', 'table',
 'max(5, trunc(max(1, base_kills) * clamp(100 + req_pct, 25, 200) / 100))',
 'code; base_kills, req_pct',
 1, 'Wave16LeagueFormulas.cs', 'Ultimatum Exterminate required monster kill count'),

('wave16_ultimatum_altar_life', 'life', 'table',
 'max(100, trunc(max(1, base_life) * max(25, 100 + inc_pct) / 100))',
 'code; base_life, inc_pct',
 1, 'Wave16LeagueFormulas.cs', 'Ultimatum Protect the Altar effective maximum life'),

('wave16_harvest_lifeforce_qty', 'lifeforce', 'table',
 'max(1, trunc(trunc(max(1, base_qty) * max(100, 100 + iiq_pct) / 100) * max(100, 100 + atlas_inc_pct) / 100))',
 'code; base_qty, iiq_pct, atlas_inc_pct',
 1, 'Wave16LeagueFormulas.cs', 'Harvest Lifeforce dropped per monster scaled by map IIQ and Atlas'),

('wave16_harvest_plot_wilt_chance', 'percent', 'table',
 'clamp(max(0, base_pct) + max(0, atlas_pct), 0, 100)',
 'code; base_pct, atlas_pct',
 1, 'Wave16LeagueFormulas.cs', 'Chance for paired Harvest crop plot to not wilt'),

('wave16_abyss_pit_count', 'count', 'table',
 'clamp(base_pits + extra_pits, 1, 6)',
 'code; base_pits, extra_pits',
 1, 'Wave16LeagueFormulas.cs', 'Number of Abyssal pits spawned along an Abyss crack'),

('wave16_abyss_monster_spawn', 'count', 'table',
 'max(1, trunc(max(1, base_count) * (100 + max(0, per_chasm_pct) * max(0, chasms_closed)) / 100))',
 'code; base_count, per_chasm_pct, chasms_closed',
 1, 'Wave16LeagueFormulas.cs', 'Abyss monster spawn count scaling per chasm closed (Reactive Swarm)'),

('wave16_betrayal_intel_gain', 'intel', 'table',
 'max(1, trunc((max(0, base_intel) + max(0, bonus_intel)) * max(100, 100 + inc_pct) / 100))',
 'code; base_intel, bonus_intel, inc_pct',
 1, 'Wave16LeagueFormulas.cs', 'Betrayal Syndicate safehouse intelligence gained on interrogation/execution'),

('wave16_betrayal_rank_gain', 'rank', 'table',
 'clamp(current_rank + delta + max(0, extra_rank), 0, 3)',
 'code; current_rank, delta, extra_rank',
 1, 'Wave16LeagueFormulas.cs', 'Betrayal Syndicate member rank clamped to 0..3'),

('wave16_incursion_timer_sec', 'seconds', 'table',
 'max(5, (max(1, base_sec) + max(0, bonus_sec)) * max(0.5, (100 + inc_pct) / 100))',
 'code; base_sec, bonus_sec, inc_pct',
 1, 'Wave16LeagueFormulas.cs', 'Alva Incursion starting timer in seconds'),

('wave16_incursion_kill_time_bonus', 'seconds', 'table',
 'max(0, base_sec) * (is_magic_or_rare != 0 ? 2 : 1)',
 'code; base_sec, is_magic_or_rare',
 1, 'Wave16LeagueFormulas.cs', 'Incursion timer extension per monster kill'),

('wave16_bestiary_extra_mods', 'count', 'table',
 'clamp(base_mods + max(0, atlas_extra), 0, 8)',
 'code; base_mods, atlas_extra',
 1, 'Wave16LeagueFormulas.cs', 'Additional modifiers on Red Beasts in area (Two-Hearted Hunt)'),

('wave16_essence_tier_upgrade', 'tier', 'table',
 'clamp(base_tier + max(0, upgrade_steps), 1, 7)',
 'code; base_tier, upgrade_steps',
 1, 'Wave16LeagueFormulas.cs', 'Essence tier upgraded by Atlas passives (1 Whispering .. 7 Deafening)'),

('wave16_strongbox_mod_count', 'count', 'table',
 'clamp(base_mods + max(0, extra_mods), 0, 8)',
 'code; base_mods, extra_mods',
 1, 'Wave16LeagueFormulas.cs', 'Strongbox modifier count including Atlas bonuses'),

('wave16_shrine_duration_sec', 'seconds', 'table',
 'max(5, base_sec * max(0.25, (100 + inc_pct) / 100))',
 'code; base_sec, inc_pct',
 1, 'Wave16LeagueFormulas.cs', 'Shrine buff duration in seconds with Atlas increased shrine duration'),

('wave16_settlers_gold_drop', 'gold', 'table',
 'max(1, trunc(trunc(max(1, base_gold) * max(100, 100 + iiq_pct) / 100) * (100 + trunc(max(0, iir_pct) / 4)) / 100))',
 'code; base_gold, iiq_pct, iir_pct',
 1, 'Wave16LeagueFormulas.cs', 'Gold drop quantity scaled by IIQ and item rarity'),

('wave16_wildwood_wisp_qty', 'wisps', 'table',
 'max(1, trunc(max(1, base_wisps) * max(0, 100 + inc_pct) / 100))',
 'code; base_wisps, inc_pct',
 1, 'Wave16LeagueFormulas.cs', 'Viridian Wildwood Wisp quantity scaled by Azmeri Atlas passives'),

('wave16_beyond_merge_radius', 'units', 'table',
 'max(5, base_radius * max(0.5, (100 + inc_pct) / 100))',
 'code; base_radius, inc_pct',
 1, 'Wave16LeagueFormulas.cs', 'Beyond portal merging radius with Atlas passives'),

('wave16_harbinger_shard_qty', 'count', 'table',
 'max(1, trunc(max(1, base_shards) * max(0, 100 + inc_pct) / 100))',
 'code; base_shards, inc_pct',
 1, 'Wave16LeagueFormulas.cs', 'Harbinger currency shard stack size'),

('wave16_torment_spirit_touch_iiq', 'percent', 'table',
 'clamp(max(0, touches) * max(0, per_touch_pct), 0, 500)',
 'code; touches, per_touch_pct',
 1, 'Wave16LeagueFormulas.cs', 'Tormented Spirit touched/possessed monster IIQ bonus'),

('wave16_rogue_exile_life_mult', 'factor', 'table',
 'max(0.25, (100 + inc_pct) / 100) * max(0.25, (100 + anarchy_more_pct) / 100)',
 'code; inc_pct, anarchy_more_pct',
 1, 'Wave16LeagueFormulas.cs', 'Rogue Exile maximum life multiplier in maps'),

('wave16_simulacrum_wave_life', 'factor', 'table',
 '1 + clamp(wave - 1, 0, 29) * 0.12',
 'code; wave',
 1, 'Wave16LeagueFormulas.cs', 'Simulacrum wave 1..30 monster life multiplier'),

('wave16_simulacrum_wave_dmg', 'factor', 'table',
 '1 + clamp(wave - 1, 0, 29) * 0.05',
 'code; wave',
 1, 'Wave16LeagueFormulas.cs', 'Simulacrum wave 1..30 monster damage multiplier'),

('wave16_maven_witness_progress', 'count', 'table',
 'min(max(1, cap), max(0, current) + 1 + max(0, extra))',
 'code; current, extra, cap',
 1, 'Wave16LeagueFormulas.cs', 'Maven witness progress count toward invitation cap'),

('wave16_eldritch_altar_upsides', 'count', 'table',
 'clamp(max(1, base_upsides) + (extra_upside != 0 ? 1 : 0), 1, 3)',
 'code; base_upsides, extra_upside',
 1, 'Wave16LeagueFormulas.cs', 'Eldritch Altar upside modifier count (Wrath of the Cosmos)');
