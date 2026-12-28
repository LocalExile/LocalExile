# Loot parity checklist (3.29.3d)

Every loot-producing path, where its numbers live and how far it is checked. Status: **covered** (source, test and live
evidence), **partial**, **data** (numbers in world.db rows with their source and confidence, read with a code fallback; the retail value is
unknown or unchecked), **hardcoded** (code literals without a data row), **missing**, **unknown-source** (no retail value
exists publicly; the fallback is named), **out-of-scope** (reason given). Sources are ranked client data, patch notes,
manifestos, poewiki/poedb, community measurements; 3.30 notes are used only for pre-3.30 behaviour. Live evidence is a
`logs/live-gateway.log` run through `scripts/dev/live.ps1`. Facts behind the drop engine: [drop data](../dev/drop-data-schema.md).

## Core pipeline

| Area | File/function | Loot source | Current weights/chances | Data table | Retail source | Status | Test | Live evidence |
|---|---|---|---|---|---|---|---|---|
| Monster kills | `KillRewards.RollKillLoot`, `ItemDrops.Roll` | normal/magic/rare/unique kills | 8% item chance; rarity chances `ItemDrops.RarityChances`; kind weights 40/4/8/48 | `system_settings` | poewiki Drop rate (8%), client rarity mods (+600/+1400/+2850% qty) | covered | `LootSystemParityTests`, `DropWeightsTests` | 2026-12-02: 95 drops from 23 rares/uniques, pickup and auto-equip |
| Minion/projectile kills | `MinionOutcomes`, `ProjectileReactions` → `RollKillLoot` | same | same | same | owner gets the kill | partial | none specific | none |
| Player/area/party/monster buckets | `Game.LootModifiersOf`, `LootModifiers` | all kills | IIQ (1+4.5q)^0.25, IIR (1+3r)^(1/3); party +23%/+53% listed items, +100% currency/gold, +50% uniques | `GameConstants` | forum 1210745 study; 3.26.0, 3.29.0 notes; client tooltip 7910 | partial | `LootSystemParityTests` | none for a party |
| Over-level penalty | `ItemDrops.DropPenaltyMultiplier` | currency, cards | -2.5%/level past area+2, char level capped 68 | `system_settings drop_penalty_*` | poewiki Drop rate | covered | `LootSystemParityTests` | 2026-12-02: L90 in 1_1_1 0 currency vs L1 7 |
| Items without rarity | `ItemDrops.NoRarityDropShare` | currency, gems, cards, scarabs from magic/rare/unique | 50% / 20% | formula | 3.30.0 notes (pre-3.30 rule) | partial | `LootSystemParityTests` | none |
| Unique selection | `ItemDrops.UniqueFromCategory`, `PickFromUniquePool` | uniques | tier weights T0–T5, density 0.12/0.28 (unknown-source) | `unique_drop_levels`, `unique_weight_overrides` | tiers: community; density: unknown-source | partial | `LootSystemParityTests` | none |
| Unique chance taper | `ItemDrops.TaperUnique` | extreme rarity | 0.15 knee | formula | unknown-source (guard) | unknown-source | none | none |
| Divine Vessel | `ItemDrops.DivineVessel` | level 68+ or maps | 0.025/0.08/0.25/1.0 × `drop_divine_vessel_chance_pct` | `system_settings` | drop level: client; rate: unknown-source | unknown-source | `SpecialStashStackTests` | none |
| Global rare drops | `ItemDrops.Roll` | Valdo box, Reliquary key, Reflecting Mist, Forbidden Tome | per-row chance | `drop_currency_sources` (GlobalRare) | unknown-source chances | partial | `LootSystemParityTests` | none |
| Gold | `KillRewards`, `ItemDrops.Gold` | kills | caps 3.0/4.0, quality +2%/q | `GameConstants GoldPlusPercentPerQuality` | player rarity on gold: unknown-source | partial | none | 2026-12-02: gold per kill |
| Campaign first-kill bonus | `ItemDrops.RollBossFirstKillBonus` | act/quest bosses | 3 rare + 2 currency / 2 + 1 | `loot_constants` | unknown-source | partial | `CampaignRetailParityTests` | none |
| Hillock starter | `ItemDrops.RollHillockStarterDrop` | Twilight Strand | 2 flasks, 2 wisdom, class weapon (Ruthless: Quickstep gem) | `loot_constants` (`hillock.*`, non-Ruthless) | unknown-source | data | `CampaignRetailParityTests` | 2026-12-02: Hillock drops; 2026-12-21: Ruthless Quickstep drop, pickup, socket and cast |

## Bosses

| Area | File/function | Loot source | Current weights/chances | Data table | Retail source | Status | Test | Live evidence |
|---|---|---|---|---|---|---|---|---|
| Boss pools | `ItemDrops.BossDrops` | 111 bosses (71 `per_boss`, 40 `pinnacle`) | normal/uber groups | `drop_boss_pools`, `drop_boss_items` | poewiki boss pages | partial | `DropDataTests` | none |
| Map bosses (224 of 252) | `BossDrops` → empty | policy `global`: global roll + boss mods | `MonsterMapBoss` +15000% rarity (client) | `drop_bosses.pool_policy` | policy documented; no per-boss pool known | partial | `DropDataTests` | none |
| Unique-map bosses (57 of 92) | same | policy `unique_map`: global roll | same | `drop_bosses.pool_policy` | policy documented; rewards tracked in the unique-map work | partial | `DropDataTests` | none |
| Campaign bosses (267 of 290) | same | policy `campaign`: first-kill bonus + global | — | `drop_bosses.pool_policy` | policy documented; no guaranteed unique known | partial | `DropDataTests` | none |
| Encounter jewels | `ItemDrops.EncounterJewels` | encounter-only uniques | per-row chance | `drop_boss_items` | poewiki | partial | `DropDataTests` | none |
| King in the Mists | `KingInMists` | 4 uniques, supports, card, 50% corpse | code | `loot_constants` (`king_in_mists.*`) | unknown-source | data | none | none |
| Sirus | `Sirus.ClaimRewards` gate, `ItemDrops.BossDrops` | normal and uber pool (`AtlasExile5`) | poewiki percents as weights | `drop_boss_pools` | poewiki `Sirus,_Awakener_of_Worlds`, poedb `Sirus%2C_Awakener_of_Worlds` | partial until live | `LootSystemParityTests` | none |
| Pinnacle bosses (Shaper, Elder, Uber Elder, Maven, Exarch, Eater, Black Star, Infinite Hunger, Incarnations, Conquerors, guardians, Catarina, Atziri/Uber) | `ItemDrops.BossDrops` | normal vs uber unique pools plus chance drops | poewiki percents as weights; unpublished rates marked `rate unknown-source` | `drop_boss_pools`, `drop_boss_items`, `drop_card_sources` | poewiki boss pages and poedb "Dropped by" (poedb wins a conflict, see boss-drops.md) | partial until live | `DropDataTests`, `LootSystemParityTests` | none |
| Breach lords | `BreachBosses` | `drop_boss_items` | data | `drop_boss_items` | poewiki | partial | none | none |
| Oshabi / Blossom | `OshabiEncounter`, `HarvestLifeforce.Blossom` | uniques, currency | data | `drop_boss_items` | poewiki | partial | none | none |
| Atlas map-boss extras | `KillRewards` → `AtlasBossExtraDrops` | map boss only | stats | client stats | client | partial | `AtlasBossDriveTests` | none |

## Maps and Atlas

| Area | File/function | Loot source | Current weights/chances | Data table | Retail source | Status | Test | Live evidence |
|---|---|---|---|---|---|---|---|---|
| Map drops | `RollMapDropForKill`, `ItemDrops.Map` | per kill | 0.004/0.012/0.05/0.20; tier spread literals; area IIQ only | `drop_multiplier_maps` 0.35 | rates: unknown-source; sustain ~4.8/map consistent with a 2025 report | partial | `AtlasKillRewardTests` | none (no map device run) |
| Voidstones / Nightmare | `ItemDrops.Map` | tier +1, T17 | 25%/stone, 0.4%/stone | code | client strings 6229, 7159 | partial | `Act11FoundationTests` | none |
| Map drop equity | `MapDropEquity` | sub-T16 banking | 3^(tier-1) | code | unknown-source | unknown-source | none | none |
| Unique maps | `ItemDrops.UniqueMapDrop` | unique map conversion | default 0.20 | `UniqueMaps.IsDropDisabled` | unknown-source weights | partial | none | none |
| T17 6 mods | `ItemRolls.RarePlan` | T17 maps | tag | client | client tag | partial | `LootSystemParityTests` | none |
| Ruthless maps | `RollMapDropForKill` | Ruthless | x0.35 + 2× map-mod qty | code | 2× qty: Announcing Ruthless; 0.35: unknown-source (3.20 sample 1.56/map consistent) | partial | none | none |
| Bonus objectives | `AtlasProgress.ApplyCompletionQuantity` | +1% qty per 4 | stat | client string 2406 | client | partial | `AtlasStatsTests` | none |
| Eldritch altars | `EldritchAltars` | upsides, duplication | 24% base, clamp 5–95 | client mods | client (3.29 values) | partial | `EldritchAltarsTests` | none |
| Maven splinters | `MavenWitnessing.DropCrescentSplinters` | splinters | 6/3/3/2 (+0–1 Void rolls) | `loot_constants` (`maven.crescent_splinters.*`) | unknown-source | data | `Act11EnvoyMavenTests` | none |
| Harbinger | `MapHarbinger`, `HarbingerCatalog` | shards | estimated weights | `loot_constants` (`harbinger.shard.*`) | unknown-source | data | `HarbingerTests` | none |
| Map influence | `MapInfluence.Drops` | influenced items | stats; -80% influenced qty | client mods | client | partial | none | none |
| Scarab pack deck | `MapScarabPacks.DropsDeck` | Stacked Deck | stat | client stat | client | partial | `ScarabPackCompletionTests` | none |
| Valdo box | `ValdoMaps.Roll` | unique, Valdo map | fallback 25 | `valdo_box_outcomes` | unknown-source weights | partial | none | none |
| Guardian/boss extra maps | `MapModApply` (boss maps) | extra maps | chanceFactor 100, min tier 14 | `loot_constants` (`map_boss.*`) | unknown-source | data | none | none |
| Torment | `MapTorment.Drops` | possessed rewards | chanceFactor 100 | `TormentCatalog`, client stats, `loot_constants` (`torment.map_chance_factor`) | 3.25.0 (+25% per spirit) | partial | `TormentTests` | none |
| Map-device mechanics that change volume | `PortalsFeature` (Unwavering Vision, Scarab of Risk), `MonsterPacks` (magic pack size) | pack and mod count | stats | client stats | client | partial | none | none |
| Apparitions | `ApparitionRewards` | influence chance | stats | client | client | out-of-scope (shrine buff, not a drop table) | `SpecialShrineTests` | none |
| Beyond | `MapBeyond` | portals | 15/8 | code | unknown-source | out-of-scope (spawns, not item weights) | `BeyondTests` | none |

## Chests and containers

| Area | File/function | Loot source | Current weights/chances | Data table | Retail source | Status | Test | Live evidence |
|---|---|---|---|---|---|---|---|---|
| Strongboxes | `StrongboxLoot.Roll` | boxes | box items × area × party (`ContainerLoot`); low container base rarity (normal-monster-like, estimated) with area/box hidden IIR; listed classes only; HardMode weights | client `Strongboxes` | poewiki Strongbox/Item quantity/Chest; client `map_disable_chest_drop_scaling` (party exception); exact retail chest rarity table unpublished; client `Strongboxes.__col2` item count assumed | partial | `StrongboxTests` | none |
| Campaign chests | `CampaignChests.DropLoot` | chests | tier literals; area × party, no player IIQ; no Ruthless chest rows exist | client `Chests`, `loot_constants` (`campaign_chest.*`) | poewiki Drop rate; client map_disable_chest_drop_scaling; `map_disable_chest_drop_scaling` read as "no party bonus for chests" (inferred from client mod id `DisablePartyScalingForChests`; live check open) | partial | none | none |
| Trick chest | `Rules.TrickChests.DropTrickChestLoot` | Merveil chest | 3 items, rarity 50 (unknown source); area × party | `loot_constants` (`trick_chest.*`) | poewiki Drop rate; client map_disable_chest_drop_scaling | partial | none | none |
| Vault piles | `MapVaultMechanism.DropTreasurePileLoot` | piles | area × party × league | client | poewiki Drop rate; client map_disable_chest_drop_scaling | partial | `MapMechanicsBatchTests` | none |
| Breach chests | `BreachTables.PlaceBreachChestRewards` | chests | 2–3/4–6 items × area × party × league (`ContainerLoot`), area rarity; no player IIQ | code, `loot_constants` (`breach.chest.*`) | poewiki Chest (area applies, player does not) | partial | none | none |
| Expedition chests | `ExpeditionEncounter.RollChestRewards` | chests | 0.22/0.08, 3–5/5–8/8–12 | `loot_constants` (`expedition.chest.*`, `expedition.dirt.*`, `expedition.monster.*`) | unknown-source | data | `ExpeditionTests` | none |
| Deepwater chests | `DeepwaterLoot` | chests | 2–4 items, rarity 100 | client `Chests`, `loot_constants` (`deepwater.rare_chest.*`) | unknown-source | data | none | none |
| Smuggler's Cache | `HeistCacheEncounter.DropLoot` | markers, contracts, blueprints | literal formulas, 50%, 15/35% | `loot_constants` (`heist.cache.*`) | unknown-source | data | `HeistCacheTests` | none |
| Settlers shipment | `MapOreEncounter.DropLostShipmentLoot` | runegrafts, currency | 2–5, gold ×2 | `loot_constants` (`settlers.map_ore.*`) | unknown-source | data | `SettlersTests` | none |
| Chests in Ruthless | `Chests.IsHardmode`/`StatsHardmode` | — | unused | client | client | missing | none | none |

## League content

| Area | File/function | Loot source | Current weights/chances | Data table | Retail source | Status | Test | Live evidence |
|---|---|---|---|---|---|---|---|---|
| Legion | `LegionRewards` | splinters, chests, hoards | literals (GUESS) + icons | `loot_constants` (`legion.*`), `legion_reward_icons` | unknown-source | partial | `LegionTests` | none |
| Blight chests | `BlightChestLoot.Roll`, `BlightChests.BankPumpUniques` | by chest type; pump uniques | weights per type; 15%/40%/10% | `loot_constants` (`blight.chest.*`, `blight.pump.*`), `drop_reward_pools` (`blight_chest_categories`, `_hardmode`, `blight_chest_types`) | poewiki (contents, 15% maps); rates unknown-source | data | none | none |
| Blight oils | `BlightChests.RollOil` | oils | 6%/5%/30% | `loot_constants` (`blight.oil.*`), `blight_oils` (pool) | unknown-source | data | none | none |
| Blight monsters | `BlightEncounter.OnDrops` | kills | ×1.5 qty/rarity | `loot_constants` (`blight.enhanced_monster.*`, `blight.ravaged_map.*`) | unknown-source | data | none | none |
| Anointing | `BlightAnointing` | anointed jewellery | 50/50 | `loot_constants` (`blight.anoint.*`) | unknown-source | data | `BlightAnointingAndSporesTests` | none |
| Ritual | `RitualFavours`, `RitualOmens` | favours, omens | literals + pools | `loot_constants` (`ritual.favour.*`), `drop_reward_pools` (`ritual_favour_currency`), `ritual_omens`, `ritual_unique_tier_price` | unknown-source | partial | `RitualTests` | none |
| Settlers bosses | `SettlersBosses` | 4 uniques, runegrafts | 0.25/0.25/0.15, uniform runegrafts | `loot_constants` (`settlers.boss.*`), `drop_reward_pools` (Settlers boss unique pools) | unknown-source | data | `SettlersTests` | none |
| Mercenary | `MercenaryEquipment`, `MercenaryEncounter` | gear, rucksack | 3%/20%, 50%, 8/5% | `loot_constants` (`mercenary.gear.*`, `mercenary.rucksack.*`), `drop_reward_pools` (`mercenary_rucksack`) | unknown-source | data | `MercenaryTests` | none |
| Expedition vendor | `ExpeditionVendor.RollGambleOutcome` | Gwennen | 8% unique | `loot_constants` (`expedition.gamble.*`) | unknown-source | data | `GamblingTests` | none |
| Breach | `BreachTables`, `BreachEncounter` | wombgifts | 0.35/0.40/0.14 | `loot_constants` (`breach.wombgift.*`) | unknown-source | data | `BreachWaveTests` | none |
| Abyss | `AbyssEncounter` | troves | 65% rare | `loot_constants` (`abyss.trove.*`), `AbyssTables` | unknown-source | partial | `AbyssEncounterTests` | none |
| Delirium | `DeliriumMirrorEncounter`, `SimulacrumRewards` | fog, Simulacrum rewards | fog 3.14 formula; reward kinds from drop tables | `drop_item_weights` (enabled `essence`, `delirium-orb`), `drop_reward_pools` (`blight_oils`, `delirium_cluster_jewels`) | 3.14 manifesto | partial | `DeliriumHeistTests` | none |
| Ultimatum | `UltimatumRewards.RollReward` | rewards | category weights | code | unknown-source | partial | `UltimatumCompletionTests` | none |
| Anarchy | `AnarchyModule.Drops` | rogue exiles | quality 5–20, 1–4 scarabs | code | unknown-source | partial | `AnarchyScarabTests` | none |
| Essence | `MapEssences` | monolith | data + `Random.Shared` | data | client | partial | `EssenceCorruptionTests` | none |
| Harvest lifeforce | `HarvestLifeforce.Roll` | lifeforce | [0,2,10,100,100] | `loot_constants` (`harvest.lifeforce.*`, `harvest.blossom.*`) | unknown-source | data | none | none |
| Delve | `DelveRewards`, `DelveTrips` | chests, Azurite | settings; Azurite literal | `loot_constants` (`delve.azurite.*`), `system_settings delve_reward_*` | unknown-source | partial | `DelveGenerationTests` | none |
| Heist missions | — | curio rewards | `heist_curio_rewards` unread | `heist_curio_rewards` | — | missing | none | none |
| Incursion | `IncursionEncounter` | architect item; treasure (no drop) | code | none | unknown-source | partial | `IncursionTests` | none |
| Sanctum | `SanctumRelics` | relics | `Random.Shared` | none | unknown-source | partial | none | none |
| Bestiary | — | — | — | — | — | out-of-scope: LocalExile/LocalExile#1874 (another contributor) | — | — |
| Betrayal | `BetrayalRewards` | leader drops, reward chests, Riker's Cloak of Tawm'r Isley | 15%/50%/5% at rank 3; Cloak 5% | code | unknown-source | partial | none | none |
| Fossils | via Delve/Harvest | — | — | `drop_item_weights` (fossil) | — | out-of-scope as a standalone source | — | — |
| Harvest card gamble | `HarvestCrafting` | — | — | — | — | out-of-scope: crafting | — | — |
| gm-commands | `Mods/Source/gm-commands` | — | — | — | — | out-of-scope: a mod | — | — |

## Encounter-only uniques without an encounter source (E4.3, 2026-12-11)

`unique_items.encounter_only = 1` keeps a unique out of the global pool, Orb of Chance, Ritual, Ultimatum and Deepwater,
so it drops only where an encounter names it. Counted on world.db built from `sql/` plus the pending updates: 757 names
in 772 rows (the 2026-12-11 audit below still sums 632). A source is an
enabled row in `drop_boss_pools`, `drop_boss_items` or `drop_reward_pools`, a `valdo_box_outcomes` or
`encounter_jewel_drop_overrides` row, or an enabled divination card's reward (`divination_card_rewards`, or a member of
its pool in `divination_reward_members`); `heist_curio_rewards` is unread and does not count. 462 names have one, 176
of them only a card (90 of the 103 Replicas only The Forward Gaze) and 12 only a pool row on Ahuatotli, Aul or Kurgal,
who spawn in no area yet. The other 170, matched to each unique's poewiki page (Item acquisition, version history):

| Group | Where | Count | Status |
|---|---|---|---|
| Drop-disabled in 3.29: former Fated, Prophecy and league-vendor uniques, retired jewels, Replicas without a Grand Heist row, legacy-base rows | - | 115 | parity: no 3.29 source (5 also named in module code) |
| Created by module code: Mercenaries, Blight chests, Warband strongboxes, Simulacrum, Machinarium, Sanctum (Lycia's relic uniques), Velka (Stormblood), Waxen Soul (Nameless Ritual), vendor recipes, Vaal corruption, fishing, Replica unique maps | module literal lists | 32 | built (no world.db row) |
| Labyrinth treasure chests: Emperor's Cunning, Winds of Change, Xirgil's Crank | `Rules.IzaroChests` drops a rich chest's roll | 3 | not built: Izaro chest themes |
| Temple of Atzoatl rooms: Apep's Supremacy, Fate of the Vaal, Mask of the Stitched Demon | — | 3 | not built |
| Delirium unique bosses in maps: Calamitous Visions, Kitava's Teachings, The Siege, Natural Affinity, The Interrogation, The Front Line, One With Nothing | `DeliriumMirrorEncounter.OnDrop` (boss branch) | 7 | built (Small cluster uniques only, 12-19) |
| Ritual: Qotra's Regulator (tier-2 reward) | `RitualFavours` uses the global roll | 1 | not built |
| Mirage Astral monsters: Saresh's Darkness | — | 1 | not built |
| Recipes and upgrades: Arborix, Cameria's Avarice, Lost Unity, Magna Eclipsis, Star of Wraeclast, The Goddess Scorned, Reckless Defence, Reclaimed Malevolence, The Utmost | — | 9 | not built |
| Boss drops with no published rate: Apex Mode (The Unbreakable), Elixir of the Unbroken Circle (Medved) | — | 2 | unknown-source |
| Unclear wiki acquisition: Apparitions | — | 1 | unknown-source |

The 2026-12-23 drop-pool audit took encounter-only uniques off the random-unique cards, the last enabled world.db source
of 48 names. 27 of them are drop-disabled in 3.29 (the nine Demigod's, nine Replicas, Talisman of the Victor, That Which
Was Taken, ...), and 11 are made by module code (the Warband uniques, Hyperboreus, Vivinsect, Pearl of Tsoatha, ...). The
3.29 source of the other 10 is not built:
- Blightwell, Natural Hierarchy and Night's Hold: Spirit Beasts, The Black Mórrigan's beastcraft.
- Rotblood Promise, The Hateful Accuser, The Queller of Minds and The Selfish Shepherd: tier 3 Ritual rewards.
- Screams of the Desiccated: Saresh. The Retch: a vendor recipe.
- Angler's Plait: rare monsters with a corrupted Slitherpinch equipped, Baited Expectations at an unpublished rate.

Boss rows: a `drop_boss_items` unique with no chance rolls only for a boss without `drop_boss_pools` uniques
(`ItemDrops.BossDrops`). The 30 such rows on bosses with a pool (Elder 12, Shaper 10, Lycia 4, Uber Neglect 3, Uber
Elder 1) never rolled: they are `enabled = 0`. The fights' wiki tables do not list them, except Impresence on the
regular Elder (its single-curse variants are not modelled) and Lycia's four relics, which the Sanctum module drops. The
92 no-chance rows left duplicate the boss's own pool rows; the Fenumus Mine variant (no pool) rolls its 4. Lycia's
drops belong to the Sanctum module (`SanctumEncounter.CompleteSanctumRun`), so `Lycia2Boss` has no enabled rows.
Ahuatotli, Aul, Kurgal, Amanamu, Ulaman and Venarius (regular and Uber) pools follow the wiki's kill samples (Tecrod's
Gaze and The Apostate now drop; Ahkeli's Mountain is in Ahuatotli's pool and Uzaza's Mountain in Kurgal's, and neither
the Delve city bosses nor Kurgal spawn yet). Eight uniques that drop
anywhere in 3.29 were `encounter_only` (the five Harbinger uniques of 3.28.0, Storm's Gift, Dead Reckoning, Unending
Hunger) and are back in the global pool, at their tier's weight; Doryani's Catalyst returned to `encounter_only = 1`
as an Atziri boss drop.

## Pending world SQL scope and checks

Stock/opt-in split (2026-12-20). Three `sql/updates/pending_world/` scripts are part of this change; all three are built by
`.github/scripts/check-sql.py --base upstream/main` and read at startup into the `DropDataProvider` snapshot.
`2_quality_currency_drop_weights.sql` was removed from stock: the owner-directed weight change and the other
owner-directed policies live in the opt-in `legacydrops` mod (LocalExile-Mods#205), not in world.db.

| Script | Scope | Ordinary vs Blighted maps; Harvest/shipping/corruption |
|---|---|---|
| `1_volatile_vaal_orb_sources.sql` | Disables the estimated ordinary Beyond `drop_currency_sources` row and tightens the `beyond_tainted_currency` pool note. | Volatile Vaal Orb remains a Sanctum deferred reward from floor 3+ or a Beyond boss in a Mirage (`MapBeyond.Drops`, recreated-area flag); ordinary Beyond monsters/bosses, campaign, Blighted map chests and Court of Chaos troves exclude it. Probe on the built tree: ordinary boss 0/9,003 and rare 0/1,000; Mirage boss 431/9,028; pool raw 440/10,000 vs filtered 0/10,000; Sanctum deferred category 36 floor 2+ only. |
| `3_heist_marker_map_drops.sql` | Moves the hardcoded Rogue's Marker map-monster rate and stack curve into `loot_constants` (`heist.marker.map_monster.*`), still server estimates. | `HeistRewards.MonsterLoot` drops Markers only from level-48+ map monsters when the instance has the `smugglers-cache` content (`GameEvents.AreaHasContent`), so campaign, non-map areas and maps without a Smuggler's Cache do not drop them; Blighted/Blight-ravaged maps are maps and follow the same cache check. Heist mission areas keep their own path, and Harvest/shipping paths do not add map Markers. |
| `4_unique_drop_source_audit.sql` | Moves 79 audited unique names to `unique_items.encounter_only = 1` (23 corrupt-only jewels, 2 Vaal upgrade results, 54 restricted/league/legacy rows) and adds only substantiated 3.29 boss/content/reward-pool rows: Twilight Temple guaranteed drops (Invictus Solaris/Vix Lunaris), Harvest T4 seed bosses (their exclusive uniques Bear's Girdle/Plume of Pursuit/The Felbog Fang; the Sacred Blossom rows already exist), Gorgon's Gaze on Talin, and Kingsmarch shipping port-quota rows (Tawhoa's Felling/Kaom's Command); global `unique_weight_overrides` / `unique_weights` are untouched. | Removes those 79 from ordinary and Blighted-map global monster uniques, Orb of Chance, Ritual, Ultimatum and Deepwater. Blight reward chests roll only their explicit `BlightUniqueNames` (Sporeguard, The Stampede, Breathstealer and the three Cowls); stock has no Rotting Legion roll. Harvest T4 bosses roll Bear's Girdle / Plume of Pursuit / The Felbog Fang once through `ItemDrops.EncounterJewels` (`drop_boss_items` rows), while `HarvestLifeforce` rolls the separate Sacred Blossom row (the three legacy T4 `drop_boss_pools` Blossom rows are deleted); Oshabi's guaranteed weighted unique rolls once through `OshabiEncounter.Drops` (skipped by `EncounterJewels`); shipping rolls the stock `settlers_shipping_special_uniques` rows through `VillageShippingService.AddSpecialShippingRewards` (mod `RewardPool` callbacks run outside the town lock/transaction); Vaal corruption keeps the 23 corrupt-only jewels in `CorruptedUniqueJewelPool` and Blood of Corruption / Malachai's Vision through `UniqueTransforms`. |

Evidence and custom-rule split for the unique audit:

- **3.29 / historical source changes:** Harvest T4 bosses (poewiki/poedb Ersi, Janaar, Namharim); Twilight Temple
  guaranteed drops (Helial/Selenia); Gorgon's Gaze on Talin, Faithbreaker in Pillars of Arun (poewiki/PoEDB);
  Grand Heist Curio Display for Font of Thunder (existing `heist_curio_rewards`); Kingsmarch shipping
  port-quota rows for Tawhoa's Felling / Kaom's Command (3.25/3.28). Full per-item sources and evidence live in
  `artifacts/unique-audit-final-summary.md`, `artifacts/unique-boss-drop-research-2026-12-19.md`,
  `artifacts/research-batch-restricted-bosses.md` and `artifacts/research-batch-league-misc.md`.
- **LocalExile custom policies (not retail 3.29; opt-in mod):** all moved out of stock world.db into the optional
  `legacydrops` mod in LocalExile-Mods#205 (`mods/legacydrops/`, runtime `GameEvents.Drops` / `RewardPool` /
  `ChestDrops` hooks and drop-pool overlays; no SQL rows remain): Atziri's Mirror (retired in 3.17.0, poewiki) on
  Uber Atziri only at half Atziri's Reflection weight; the legacy/drop-disabled boss assignments; Delve Primordial
  Might/Harmony/Eminence mapped to Aul, the Crystal King (Delve city chests are not simulated); Mirage Coin of
  Restoration substitutes mapped to Ridan, Afarud Commander (Fleshrender/Skysunder) and Saresh, of the Weeping Black
  (its uniques; Coin UI is not modelled); Honoured Alliance / Warrior's Tale / Serle's Masterwork shipping
  assignments; Rotting Legion on Blight reward chests only in Blighted/Blight-ravaged maps (never ordinary maps); and
  Armourer's Scrap / Blacksmith's Whetstone monster-kill weights x0.5 (stock keeps 220/180). The stock
  `unique_items.encounter_only = 1` rows still keep these names out of the global pool.
- **Integrity and check references:** the save/stash integrity files in this PR are
  `src/GameServer.Gateway/Saves/AccountStash.cs` and `AccountStash.Breach.cs` (with `AccountStash.Unique.cs` as the
  sibling page API); `PlayerInventories.cs` is not touched by the fixes (the stale PR-body reference to it is removed).
  Checks: SQL style and clean from-scratch build for all three scripts; stock world.db built from sql/ has the stock
  36 `drop_currency_weights` rows (Armourer's Scrap 220, Blacksmith's Whetstone 180), no custom boss/shipping/reward-pool
  rows, and Rotting Legion encounter-only with no stock source; opt-in mod helpers and `GameEvents` hooks tested
  separately; in-memory migration check counting the 79 distinct removed names; Data, Core and Gateway suites; focused
  probes for Harvest/shipping/corruption and ordinary vs Blighted unique pools recorded in
  `artifacts/pr2524-review2-harness-2026-12-20.log`.
