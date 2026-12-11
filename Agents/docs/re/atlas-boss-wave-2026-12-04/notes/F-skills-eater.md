# F - The Eater of Worlds: complete skill and stat table

Client tables read from `data/client.db` (read-only), PoE **3.29.3c, build 327984**.
Every number below is tagged with the table and row it came from; the tag `read-in-build` means it was read out of the 3.29.3c tables in this session.
Generator: `F:/LocalExile-RE-Database/Tools/re/out/maven/dump_eater.py` (regenerates both this note's data and `eater-skills.json`).

Boss metadata: `Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss` (`MonsterVarieties._row=9590`, `read-in-build`).

## 0. Arena

| WorldAreas | _row | Id | Name | AreaLevel | Bosses_MonsterVarietiesKeys |
|---|---|---|---|---|---|
| `read-in-build` | 1301 | `MapWorldsPrimordialBoss4` | Absence of Symmetry and Harmony | **84** | `[9590]` |

The arena's own `Bosses_MonsterVarietiesKeys` points at `MonsterVarieties._row` **[9590]**, which is the plain `ConsumeBoss` row - so area level 84 is the level the boss is actually fought at, and the numbers in section 4 use it (`read-in-build`).

## 1. Variants

| MonsterVarieties._row | Id | Name | Life ×| Damage ×| AttackSpeed | BossHealthBar | MonsterTypesKey | AilmentThreshold | GE count |
|---|---|---|---|---|---|---|---|---|---|
| 9590 | `ConsumeBoss` | The Eater of Worlds | 1400 | 300 | 1500 | 1 | 3115 | 294 | 32 |
| 9591 | `ConsumeBossGauntlet` | The Eater of Worlds | 1400 | 300 | 1500 | 1 | 3115 | 294 | 37 |
| 9592 | `ConsumeBossTentacle` | Tentacle | 100 | 150 | 1500 | 0 | 3116 | 100 | 2 |
| 9593 | `ConsumeBossSkyscraperTentacle_` | Giant Tentacle | 100 | 150 | 1500 | 0 | 3116 | 100 | 1 |
| 9594 | `ConsumeBossStalkerOrb` | Daemon | 100 | 100 | 1000 | 0 | 1155 | 100 | 2 |
| 9595 | `ConsumeBossStalkerOrbElderGAUNTLET_` | Daemon | 100 | 100 | 1000 | 0 | 1155 | 100 | 2 |
| 9597 | `ConsumeBossStalkerOrbUberMaps__` | Daemon | 100 | 100 | 1000 | 0 | 1155 | 100 | 2 |
| 9596 | `PrimordialAltarBossTentacle` | Tentacle | 100 | 150 | 1500 | 0 | 3116 | 100 | 1 |

All rows `MonsterVarieties`, `read-in-build`. `MonsterSegmentsKey` and `MonsterArmoursKey` are **NULL on every one of these variants** - no named segments, no per-part armour table (see section 5).

The two boss rows differ in exactly **6 of 100 columns** (column-by-column diff, `read-in-build`): `_row` (9590/9591), `Id`, `BaseMonsterTypeIndex`, `HASH16` (22690/5257), `ModsKeys` (Gauntlet appends `4121`), and `GrantedEffectsKeys` (Gauntlet appends the 5 geyser effects). Every stat column - life, damage, speed, types, tags, agro range, ailment threshold - is identical.

## 2. `Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss` - 32 skills

`MonsterVarieties._row=9590`, LifeMultiplier 1400, DamageMultiplier 300, AttackSpeed 1500, BossHealthBar 1, MonsterTypesKey 3115, AilmentThreshold 294 (`read-in-build`).

| # | GrantedEffects.Id | _row | CastTime ms | ActiveSkills.Id | ActionType (_row/HASH16) | Cooldown ms | AttackTime ms | BaseEff | IncEff | const stats |
|---|---|---|---|---|---|---|---|---|---|---|
| 1 | `MeleeAtAnimationSpeedUnique` | 420 | 1000 | melee | Melee (47/45448) | 0 | 0 | 0.0 | 0.0 | _none_ |
| 2 | `DTTConsumeBossDash` | 10554 | 1200 | dash_to_target | DashToTarget (975/9978) | 8000 | 0 | 1.0 | 0.0 | `leap_slam_minimum_distance` = 60<br>`spell_maximum_action_distance_+%` = -40 |
| 3 | `DTTConsumeBossDashSlam` | 10555 | 4000 | dash_to_target | DashToTarget (975/9978) | 0 | 0 | 1.0 | 0.0 | `leap_slam_minimum_distance` = 60<br>`spell_maximum_action_distance_+%` = -40 |
| 4 | `GSConsumeBossDisintegrateBeam` | 7381 | 2500 | geometry_spell | GeometrySpell (807/52470) | 7000 | 0 | 6.0 | 0.05000000074505806 | `shock_minimum_damage_taken_increase_%` = 30 |
| 5 | `EASConsumeBossOmegaTentacles` | 8269 | 4333 | empty_action_spell | EmptyActionSpell (732/18594) | 10000 | 0 | 1.0 | 0.0 | _none_ |
| 6 | `GTConsumeBossTentacleDonut` | 10250 | 1000 | geometry_trigger | GeometryTrigger (959/10221) | 0 | 0 | 1.0 | 0.0 | _none_ |
| 7 | `SSMAtlasInvadersConsumeBossTentacles` | 3608 | 1000 | summon_specific_monsters_on_target | SummonSpecificMonsters (292/50489) | 0 | 0 | 1.0 | 0.0 | `number_of_monsters_to_summon` = 1<br>`alternate_minion` = 590<br>`summon_specific_monsters_radius_+%` = -90 |
| 8 | `EASConsumeBossBonked` | 8257 | 2000 | empty_action_spell | EmptyActionSpell (732/18594) | 0 | 0 | 1.0 | 0.0 | _none_ |
| 9 | `GSConsumeBossDashSlam` | 7383 | 1000 | geometry_spell | GeometrySpell (807/52470) | 0 | 0 | 5.099999904632568 | 0.0560000017285347 | `shock_minimum_damage_taken_increase_%` = 30 |
| 10 | `GSConsumeBossSlam` | 7392 | 4000 | geometry_spell | GeometrySpell (807/52470) | 10000 | 0 | 5.550000190734863 | 0.05999999865889549 | _none_ |
| 11 | `ConsumeBossDoomLaser` | 12193 | 1000 | single_ground_laser | SingleGroundLaser (912/29230) | 0 | 0 | 1.149999976158142 | 0.03099999949336052 | `base_secondary_skill_effect_duration` = 2500<br>`active_skill_base_radius_+` = 10<br>`monster_penalty_against_minions_damage_+%_final_vs_player_minions` = -65 |
| 12 | `SSMAtlasInvadersConsumeBossMegaTentacles` | 3626 | 1000 | summon_specific_monsters_on_target | SummonSpecificMonsters (292/50489) | 0 | 0 | 1.0 | 0.0 | `number_of_monsters_to_summon` = 1<br>`alternate_minion` = 608<br>`summon_specific_monsters_radius_+%` = -99 |
| 13 | `GTConsumeBossTentaclePattern1` | 10259 | 1000 | geometry_trigger | GeometryTrigger (959/10221) | 0 | 0 | 1.0 | 0.0 | _none_ |
| 14 | `GTConsumeBossTentaclePattern2` | 10260 | 1000 | geometry_trigger | GeometryTrigger (959/10221) | 0 | 0 | 1.0 | 0.0 | _none_ |
| 15 | `GTConsumeBossTentaclePattern3` | 10261 | 1000 | geometry_trigger | GeometryTrigger (959/10221) | 0 | 0 | 1.0 | 0.0 | _none_ |
| 16 | `GTConsumeBossTentaclePattern4` | 10262 | 1000 | geometry_trigger | GeometryTrigger (959/10221) | 0 | 0 | 1.0 | 0.0 | _none_ |
| 17 | `GTConsumeBossTentaclePattern5` | 10263 | 1000 | geometry_trigger | GeometryTrigger (959/10221) | 0 | 0 | 1.0 | 0.0 | _none_ |
| 18 | `DoLiterallyNothing` | 11442 | 1000 | do_nothing | DoNothing (1073/926) | 0 | 0 | 0.0 | 0.0 | _none_ |
| 19 | `SOConsumeBossBigTentacle` | 9887 | 1000 | spawn_object | SpawnObject (910/46169) | 0 | 0 | 1.0 | 0.0 | _none_ |
| 20 | `GAConsumeBossTentacleSlam` | 7400 | 1000 | geometry_attack | GeometryAttack (806/55741) | 0 | 0 | 1.0 | 0.0 | `skill_physical_damage_%_to_convert_to_lightning` = 75 |
| 21 | `EASConsumeBossSummonStalkerOrbs` | 8271 | 1000 | empty_action_spell | EmptyActionSpell (732/18594) | 20000 | 0 | 1.0 | 0.0 | _none_ |
| 22 | `SOConsumeBossBigTentacle2` | 9888 | 1000 | spawn_object | SpawnObject (910/46169) | 0 | 0 | 1.0 | 0.0 | _none_ |
| 23 | `GSTangleUltimateNuke` | 7402 | 1000 | geometry_spell | GeometrySpell (807/52470) | 0 | 0 | 10.0 | 0.06968999654054642 | `monster_penalty_against_minions_damage_+%_final_vs_player_minions` = -95<br>`active_skill_area_of_effect_radius_+%_final` = 40 |
| 24 | `GAConsumeBossTentacleSlamRetract` | 7403 | 1000 | geometry_attack | GeometryAttack (806/55741) | 0 | 0 | 1.0 | 0.0 | `skill_physical_damage_%_to_convert_to_lightning` = 75 |
| 25 | `GAConsumeBossTentacleSlamEmerge` | 7404 | 1000 | geometry_attack | GeometryAttack (806/55741) | 0 | 0 | 1.0 | 0.0 | `skill_physical_damage_%_to_convert_to_lightning` = 75 |
| 26 | `GTConsumeBossTentacleDonutUber` | 10251 | 1000 | geometry_trigger | GeometryTrigger (959/10221) | 0 | 0 | 1.0 | 0.0 | _none_ |
| 27 | `GTConsumeBossTentaclePatternUber` | 10264 | 1000 | geometry_trigger | GeometryTrigger (959/10221) | 0 | 0 | 1.0 | 0.0 | _none_ |
| 28 | `SOConsumeBossBigTentacleUber` | 9889 | 1000 | spawn_object | SpawnObject (910/46169) | 0 | 0 | 1.0 | 0.0 | _none_ |
| 29 | `GTConsumeBossTentacleRuckusUber` | 10265 | 1000 | geometry_trigger | GeometryTrigger (959/10221) | 0 | 0 | 1.0 | 0.0 | _none_ |
| 30 | `EASConsumeBossUberBeam` | 8273 | 2730 | empty_action_spell | EmptyActionSpell (732/18594) | 7000 | 0 | 1.0 | 0.0 | _none_ |
| 31 | `GSConsumeBossDisintegrateBeamTriggered` | 7382 | 2500 | geometry_spell | GeometrySpell (807/52470) | 0 | 0 | 6.0 | 0.05000000074505806 | `shock_minimum_damage_taken_increase_%` = 30<br>`active_skill_area_of_effect_radius_+%_final` = 50 |
| 32 | `GAConsumeBossTentacleSlamSmall` | 7401 | 1000 | geometry_attack | GeometryAttack (806/55741) | 0 | 0 | 1.0 | 0.0 | `skill_physical_damage_%_to_convert_to_lightning` = 75 |

## 2.x `Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBossGauntlet` - 37 skills

`MonsterVarieties._row=9591`, LifeMultiplier 1400, DamageMultiplier 300, AttackSpeed 1500, BossHealthBar 1, MonsterTypesKey 3115, AilmentThreshold 294 (`read-in-build`).

| # | GrantedEffects.Id | _row | CastTime ms | ActiveSkills.Id | ActionType (_row/HASH16) | Cooldown ms | AttackTime ms | BaseEff | IncEff | const stats |
|---|---|---|---|---|---|---|---|---|---|---|
| 1 | `MeleeAtAnimationSpeedUnique` | 420 | 1000 | melee | Melee (47/45448) | 0 | 0 | 0.0 | 0.0 | _none_ |
| 2 | `DTTConsumeBossDash` | 10554 | 1200 | dash_to_target | DashToTarget (975/9978) | 8000 | 0 | 1.0 | 0.0 | `leap_slam_minimum_distance` = 60<br>`spell_maximum_action_distance_+%` = -40 |
| 3 | `DTTConsumeBossDashSlam` | 10555 | 4000 | dash_to_target | DashToTarget (975/9978) | 0 | 0 | 1.0 | 0.0 | `leap_slam_minimum_distance` = 60<br>`spell_maximum_action_distance_+%` = -40 |
| 4 | `GSConsumeBossDisintegrateBeam` | 7381 | 2500 | geometry_spell | GeometrySpell (807/52470) | 7000 | 0 | 6.0 | 0.05000000074505806 | `shock_minimum_damage_taken_increase_%` = 30 |
| 5 | `EASConsumeBossOmegaTentacles` | 8269 | 4333 | empty_action_spell | EmptyActionSpell (732/18594) | 10000 | 0 | 1.0 | 0.0 | _none_ |
| 6 | `GTConsumeBossTentacleDonut` | 10250 | 1000 | geometry_trigger | GeometryTrigger (959/10221) | 0 | 0 | 1.0 | 0.0 | _none_ |
| 7 | `SSMAtlasInvadersConsumeBossTentacles` | 3608 | 1000 | summon_specific_monsters_on_target | SummonSpecificMonsters (292/50489) | 0 | 0 | 1.0 | 0.0 | `number_of_monsters_to_summon` = 1<br>`alternate_minion` = 590<br>`summon_specific_monsters_radius_+%` = -90 |
| 8 | `EASConsumeBossBonked` | 8257 | 2000 | empty_action_spell | EmptyActionSpell (732/18594) | 0 | 0 | 1.0 | 0.0 | _none_ |
| 9 | `GSConsumeBossDashSlam` | 7383 | 1000 | geometry_spell | GeometrySpell (807/52470) | 0 | 0 | 5.099999904632568 | 0.0560000017285347 | `shock_minimum_damage_taken_increase_%` = 30 |
| 10 | `GSConsumeBossSlam` | 7392 | 4000 | geometry_spell | GeometrySpell (807/52470) | 10000 | 0 | 5.550000190734863 | 0.05999999865889549 | _none_ |
| 11 | `ConsumeBossDoomLaser` | 12193 | 1000 | single_ground_laser | SingleGroundLaser (912/29230) | 0 | 0 | 1.149999976158142 | 0.03099999949336052 | `base_secondary_skill_effect_duration` = 2500<br>`active_skill_base_radius_+` = 10<br>`monster_penalty_against_minions_damage_+%_final_vs_player_minions` = -65 |
| 12 | `SSMAtlasInvadersConsumeBossMegaTentacles` | 3626 | 1000 | summon_specific_monsters_on_target | SummonSpecificMonsters (292/50489) | 0 | 0 | 1.0 | 0.0 | `number_of_monsters_to_summon` = 1<br>`alternate_minion` = 608<br>`summon_specific_monsters_radius_+%` = -99 |
| 13 | `GTConsumeBossTentaclePattern1` | 10259 | 1000 | geometry_trigger | GeometryTrigger (959/10221) | 0 | 0 | 1.0 | 0.0 | _none_ |
| 14 | `GTConsumeBossTentaclePattern2` | 10260 | 1000 | geometry_trigger | GeometryTrigger (959/10221) | 0 | 0 | 1.0 | 0.0 | _none_ |
| 15 | `GTConsumeBossTentaclePattern3` | 10261 | 1000 | geometry_trigger | GeometryTrigger (959/10221) | 0 | 0 | 1.0 | 0.0 | _none_ |
| 16 | `GTConsumeBossTentaclePattern4` | 10262 | 1000 | geometry_trigger | GeometryTrigger (959/10221) | 0 | 0 | 1.0 | 0.0 | _none_ |
| 17 | `GTConsumeBossTentaclePattern5` | 10263 | 1000 | geometry_trigger | GeometryTrigger (959/10221) | 0 | 0 | 1.0 | 0.0 | _none_ |
| 18 | `DoLiterallyNothing` | 11442 | 1000 | do_nothing | DoNothing (1073/926) | 0 | 0 | 0.0 | 0.0 | _none_ |
| 19 | `SOConsumeBossBigTentacle` | 9887 | 1000 | spawn_object | SpawnObject (910/46169) | 0 | 0 | 1.0 | 0.0 | _none_ |
| 20 | `GAConsumeBossTentacleSlam` | 7400 | 1000 | geometry_attack | GeometryAttack (806/55741) | 0 | 0 | 1.0 | 0.0 | `skill_physical_damage_%_to_convert_to_lightning` = 75 |
| 21 | `EASConsumeBossSummonStalkerOrbs` | 8271 | 1000 | empty_action_spell | EmptyActionSpell (732/18594) | 20000 | 0 | 1.0 | 0.0 | _none_ |
| 22 | `SOConsumeBossBigTentacle2` | 9888 | 1000 | spawn_object | SpawnObject (910/46169) | 0 | 0 | 1.0 | 0.0 | _none_ |
| 23 | `GSTangleUltimateNuke` | 7402 | 1000 | geometry_spell | GeometrySpell (807/52470) | 0 | 0 | 10.0 | 0.06968999654054642 | `monster_penalty_against_minions_damage_+%_final_vs_player_minions` = -95<br>`active_skill_area_of_effect_radius_+%_final` = 40 |
| 24 | `GAConsumeBossTentacleSlamRetract` | 7403 | 1000 | geometry_attack | GeometryAttack (806/55741) | 0 | 0 | 1.0 | 0.0 | `skill_physical_damage_%_to_convert_to_lightning` = 75 |
| 25 | `GAConsumeBossTentacleSlamEmerge` | 7404 | 1000 | geometry_attack | GeometryAttack (806/55741) | 0 | 0 | 1.0 | 0.0 | `skill_physical_damage_%_to_convert_to_lightning` = 75 |
| 26 | `GTConsumeBossTentacleDonutUber` | 10251 | 1000 | geometry_trigger | GeometryTrigger (959/10221) | 0 | 0 | 1.0 | 0.0 | _none_ |
| 27 | `GTConsumeBossTentaclePatternUber` | 10264 | 1000 | geometry_trigger | GeometryTrigger (959/10221) | 0 | 0 | 1.0 | 0.0 | _none_ |
| 28 | `SOConsumeBossBigTentacleUber` | 9889 | 1000 | spawn_object | SpawnObject (910/46169) | 0 | 0 | 1.0 | 0.0 | _none_ |
| 29 | `GTConsumeBossTentacleRuckusUber` | 10265 | 1000 | geometry_trigger | GeometryTrigger (959/10221) | 0 | 0 | 1.0 | 0.0 | _none_ |
| 30 | `EASConsumeBossUberBeam` | 8273 | 2730 | empty_action_spell | EmptyActionSpell (732/18594) | 7000 | 0 | 1.0 | 0.0 | _none_ |
| 31 | `GSConsumeBossDisintegrateBeamTriggered` | 7382 | 2500 | geometry_spell | GeometrySpell (807/52470) | 0 | 0 | 6.0 | 0.05000000074505806 | `shock_minimum_damage_taken_increase_%` = 30<br>`active_skill_area_of_effect_radius_+%_final` = 50 |
| 32 | `GAConsumeBossTentacleSlamSmall` | 7401 | 1000 | geometry_attack | GeometryAttack (806/55741) | 0 | 0 | 1.0 | 0.0 | `skill_physical_damage_%_to_convert_to_lightning` = 75 |
| 33 | `KalguurAdmiralGeyserDamage` | 12502 | 1000 | geometry_spell | GeometrySpell (807/52470) | 0 | 0 | 2.0 | 0.03999999910593033 | `chill_minimum_slow_%` = 25<br>`active_skill_chill_duration_+%_final` = 100<br>`monster_penalty_against_minions_damage_+%_final_vs_player_minions` = -50 |
| 34 | `KalguurAdmiralSpawnGeyser` | 12504 | 1000 | spawn_object | SpawnObject (910/46169) | 0 | 0 | 1.0 | 0.0 | _none_ |
| 35 | `KalguurAdmiralSummonGeyserGTOuterBounds` | 12493 | 1000 | geometry_trigger | GeometryTrigger (959/10221) | 0 | 0 | 1.0 | 0.0 | _none_ |
| 36 | `KalguurAdmiralSummonGeyserGTInner` | 12496 | 1000 | geometry_trigger | GeometryTrigger (959/10221) | 0 | 0 | 1.0 | 0.0 | _none_ |
| 37 | `KalguurAdmiralSummonGeyserGTCentre` | 12497 | 1000 | geometry_trigger | GeometryTrigger (959/10221) | 0 | 0 | 1.0 | 0.0 | _none_ |

**The 5 Gauntlet-only granted effects** (rows present only on this variant, `read-in-build` `MonsterVarieties.GrantedEffectsKeys`):

| _row | GrantedEffects.Id | ActiveSkills.Id | ActionType | BaseEff | const stats | what it is |
|---|---|---|---|---|---|---|
| 12502 | `KalguurAdmiralGeyserDamage` | `geometry_spell` | GeometrySpell | 2.0 | `chill_minimum_slow_%` = 25<br>`active_skill_chill_duration_+%_final` = 100<br>`monster_penalty_against_minions_damage_+%_final_vs_player_minions` = -50 | the geyser's damaging area (chill + minion damage penalty) |
| 12504 | `KalguurAdmiralSpawnGeyser` | `spawn_object` | SpawnObject | 1.0 | _none_ | `spawn_object` - creates the geyser object |
| 12493 | `KalguurAdmiralSummonGeyserGTOuterBounds` | `geometry_trigger` | GeometryTrigger | 1.0 | _none_ | outer-ring geometry trigger |
| 12496 | `KalguurAdmiralSummonGeyserGTInner` | `geometry_trigger` | GeometryTrigger | 1.0 | _none_ | inner-ring geometry trigger |
| 12497 | `KalguurAdmiralSummonGeyserGTCentre` | `geometry_trigger` | GeometryTrigger | 1.0 | _none_ | centre geometry trigger |

They are the **Kalguur Admiral's geyser set**, reused verbatim on the Gauntlet variant (`Kalguur` name prefix; same stat sets `KalguurAdmiralGeyserDamage` / `KalguurAdmiralSummonGeysersGT`, `read-in-build`). So the Gauntlet Eater gains a geyser ring attack on top of the normal 32-skill kit - three concentric geometry triggers (outer / inner / centre) plus one `spawn_object` and one damage stat set with BaseEffectiveness 2.0.

## 2.x `Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBossTentacle` - 2 skills

`MonsterVarieties._row=9592`, LifeMultiplier 100, DamageMultiplier 150, AttackSpeed 1500, BossHealthBar 0, MonsterTypesKey 3116, AilmentThreshold 100 (`read-in-build`).

| # | GrantedEffects.Id | _row | CastTime ms | ActiveSkills.Id | ActionType (_row/HASH16) | Cooldown ms | AttackTime ms | BaseEff | IncEff | const stats |
|---|---|---|---|---|---|---|---|---|---|---|
| 1 | `ConsumeBossTentacleSlap1` | 596 | 1000 | melee | Melee (47/45448) | 0 | 0 | 0.0 | 0.0 | `skill_physical_damage_%_to_convert_to_lightning` = 75 |
| 2 | `ConsumeBossTentacleSlap2` | 597 | 1000 | melee | Melee (47/45448) | 0 | 0 | 0.0 | 0.0 | `skill_physical_damage_%_to_convert_to_lightning` = 75 |

## 2.x `Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBossSkyscraperTentacle_` - 1 skills

`MonsterVarieties._row=9593`, LifeMultiplier 100, DamageMultiplier 150, AttackSpeed 1500, BossHealthBar 0, MonsterTypesKey 3116, AilmentThreshold 100 (`read-in-build`).

| # | GrantedEffects.Id | _row | CastTime ms | ActiveSkills.Id | ActionType (_row/HASH16) | Cooldown ms | AttackTime ms | BaseEff | IncEff | const stats |
|---|---|---|---|---|---|---|---|---|---|---|
| 1 | `EASConsumeBossOmegaTentacleSlam` | 8270 | 2166 | empty_action_spell | EmptyActionSpell (732/18594) | 0 | 0 | 1.0 | 0.0 | _none_ |

## 2.x `Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBossStalkerOrb` - 2 skills

`MonsterVarieties._row=9594`, LifeMultiplier 100, DamageMultiplier 100, AttackSpeed 1000, BossHealthBar 0, MonsterTypesKey 1155, AilmentThreshold 100 (`read-in-build`).

| # | GrantedEffects.Id | _row | CastTime ms | ActiveSkills.Id | ActionType (_row/HASH16) | Cooldown ms | AttackTime ms | BaseEff | IncEff | const stats |
|---|---|---|---|---|---|---|---|---|---|---|
| 1 | `DoLiterallyNothing` | 11442 | 1000 | do_nothing | DoNothing (1073/926) | 0 | 0 | 0.0 | 0.0 | _none_ |
| 2 | `CGEConsumeBossOrbDrippings` | 5739 | 1000 | monster_cast_ground_effect | CastGroundEffect (470/19462) | 0 | 0 | 1.0 | 0.0 | `ground_lightning_art_variation` = 5<br>`active_skill_area_of_effect_radius_+%_final` = -50 |

## 2.x `Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBossStalkerOrbElderGAUNTLET_` - 2 skills

`MonsterVarieties._row=9595`, LifeMultiplier 100, DamageMultiplier 100, AttackSpeed 1000, BossHealthBar 0, MonsterTypesKey 1155, AilmentThreshold 100 (`read-in-build`).

| # | GrantedEffects.Id | _row | CastTime ms | ActiveSkills.Id | ActionType (_row/HASH16) | Cooldown ms | AttackTime ms | BaseEff | IncEff | const stats |
|---|---|---|---|---|---|---|---|---|---|---|
| 1 | `DoLiterallyNothing` | 11442 | 1000 | do_nothing | DoNothing (1073/926) | 0 | 0 | 0.0 | 0.0 | _none_ |
| 2 | `CGEConsumeBossOrbDrippings` | 5739 | 1000 | monster_cast_ground_effect | CastGroundEffect (470/19462) | 0 | 0 | 1.0 | 0.0 | `ground_lightning_art_variation` = 5<br>`active_skill_area_of_effect_radius_+%_final` = -50 |

## 2.x `Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBossStalkerOrbUberMaps__` - 2 skills

`MonsterVarieties._row=9597`, LifeMultiplier 100, DamageMultiplier 100, AttackSpeed 1000, BossHealthBar 0, MonsterTypesKey 1155, AilmentThreshold 100 (`read-in-build`).

| # | GrantedEffects.Id | _row | CastTime ms | ActiveSkills.Id | ActionType (_row/HASH16) | Cooldown ms | AttackTime ms | BaseEff | IncEff | const stats |
|---|---|---|---|---|---|---|---|---|---|---|
| 1 | `DoLiterallyNothing` | 11442 | 1000 | do_nothing | DoNothing (1073/926) | 0 | 0 | 0.0 | 0.0 | _none_ |
| 2 | `CGEConsumeBossOrbDrippings` | 5739 | 1000 | monster_cast_ground_effect | CastGroundEffect (470/19462) | 0 | 0 | 1.0 | 0.0 | `ground_lightning_art_variation` = 5<br>`active_skill_area_of_effect_radius_+%_final` = -50 |

## 2.x `Metadata/Monsters/AtlasInvaders/ConsumeMonsters/PrimordialAltarBossTentacle` - 1 skills

`MonsterVarieties._row=9596`, LifeMultiplier 100, DamageMultiplier 150, AttackSpeed 1500, BossHealthBar 0, MonsterTypesKey 3116, AilmentThreshold 100 (`read-in-build`).

| # | GrantedEffects.Id | _row | CastTime ms | ActiveSkills.Id | ActionType (_row/HASH16) | Cooldown ms | AttackTime ms | BaseEff | IncEff | const stats |
|---|---|---|---|---|---|---|---|---|---|---|
| 1 | `MeleeAtAnimationSpeed` | 407 | 1000 | melee | Melee (47/45448) | 0 | 0 | 0.0 | 0.0 | _none_ |

## 3. Constant-stat dumps for the damaging / summoning skills

These are the interesting numbers: conversion, durations, radii, counts. `GrantedEffectStatSets._row` -> `ConstantStats` (a list of `Stats._row`) zipped with `ConstantStatsValues`, resolved through `Stats.Id`. All `read-in-build`.

| GrantedEffect (_row) | statSet _row | BaseEff | IncEff | constant stat = value |
|---|---|---|---|---|
| `DTTConsumeBossDash` (10554) | 10514 | 1.0 | 0.0 | `leap_slam_minimum_distance` = 60<br>`spell_maximum_action_distance_+%` = -40 |
| `DTTConsumeBossDashSlam` (10555) | 10515 | 1.0 | 0.0 | `leap_slam_minimum_distance` = 60<br>`spell_maximum_action_distance_+%` = -40 |
| `GSConsumeBossDisintegrateBeam` (7381) | 7386 | 6.0 | 0.05000000074505806 | `shock_minimum_damage_taken_increase_%` = 30 |
| `SSMAtlasInvadersConsumeBossTentacles` (3608) | 3617 | 1.0 | 0.0 | `number_of_monsters_to_summon` = 1<br>`alternate_minion` = 590<br>`summon_specific_monsters_radius_+%` = -90 |
| `GSConsumeBossDashSlam` (7383) | 7388 | 5.099999904632568 | 0.0560000017285347 | `shock_minimum_damage_taken_increase_%` = 30 |
| `ConsumeBossDoomLaser` (12193) | 12142 | 1.149999976158142 | 0.03099999949336052 | `base_secondary_skill_effect_duration` = 2500<br>`active_skill_base_radius_+` = 10<br>`monster_penalty_against_minions_damage_+%_final_vs_player_minions` = -65 |
| `SSMAtlasInvadersConsumeBossMegaTentacles` (3626) | 3635 | 1.0 | 0.0 | `number_of_monsters_to_summon` = 1<br>`alternate_minion` = 608<br>`summon_specific_monsters_radius_+%` = -99 |
| `GAConsumeBossTentacleSlam` (7400) | 7405 | 1.0 | 0.0 | `skill_physical_damage_%_to_convert_to_lightning` = 75 |
| `GSTangleUltimateNuke` (7402) | 7407 | 10.0 | 0.06968999654054642 | `monster_penalty_against_minions_damage_+%_final_vs_player_minions` = -95<br>`active_skill_area_of_effect_radius_+%_final` = 40 |
| `GAConsumeBossTentacleSlamRetract` (7403) | 7408 | 1.0 | 0.0 | `skill_physical_damage_%_to_convert_to_lightning` = 75 |
| `GAConsumeBossTentacleSlamEmerge` (7404) | 7409 | 1.0 | 0.0 | `skill_physical_damage_%_to_convert_to_lightning` = 75 |
| `GSConsumeBossDisintegrateBeamTriggered` (7382) | 7387 | 6.0 | 0.05000000074505806 | `shock_minimum_damage_taken_increase_%` = 30<br>`active_skill_area_of_effect_radius_+%_final` = 50 |
| `GAConsumeBossTentacleSlamSmall` (7401) | 7406 | 1.0 | 0.0 | `skill_physical_damage_%_to_convert_to_lightning` = 75 |
| `DTTConsumeBossDash` (10554) | 10514 | 1.0 | 0.0 | `leap_slam_minimum_distance` = 60<br>`spell_maximum_action_distance_+%` = -40 |
| `DTTConsumeBossDashSlam` (10555) | 10515 | 1.0 | 0.0 | `leap_slam_minimum_distance` = 60<br>`spell_maximum_action_distance_+%` = -40 |
| `GSConsumeBossDisintegrateBeam` (7381) | 7386 | 6.0 | 0.05000000074505806 | `shock_minimum_damage_taken_increase_%` = 30 |
| `SSMAtlasInvadersConsumeBossTentacles` (3608) | 3617 | 1.0 | 0.0 | `number_of_monsters_to_summon` = 1<br>`alternate_minion` = 590<br>`summon_specific_monsters_radius_+%` = -90 |
| `GSConsumeBossDashSlam` (7383) | 7388 | 5.099999904632568 | 0.0560000017285347 | `shock_minimum_damage_taken_increase_%` = 30 |
| `ConsumeBossDoomLaser` (12193) | 12142 | 1.149999976158142 | 0.03099999949336052 | `base_secondary_skill_effect_duration` = 2500<br>`active_skill_base_radius_+` = 10<br>`monster_penalty_against_minions_damage_+%_final_vs_player_minions` = -65 |
| `SSMAtlasInvadersConsumeBossMegaTentacles` (3626) | 3635 | 1.0 | 0.0 | `number_of_monsters_to_summon` = 1<br>`alternate_minion` = 608<br>`summon_specific_monsters_radius_+%` = -99 |
| `GAConsumeBossTentacleSlam` (7400) | 7405 | 1.0 | 0.0 | `skill_physical_damage_%_to_convert_to_lightning` = 75 |
| `GSTangleUltimateNuke` (7402) | 7407 | 10.0 | 0.06968999654054642 | `monster_penalty_against_minions_damage_+%_final_vs_player_minions` = -95<br>`active_skill_area_of_effect_radius_+%_final` = 40 |
| `GAConsumeBossTentacleSlamRetract` (7403) | 7408 | 1.0 | 0.0 | `skill_physical_damage_%_to_convert_to_lightning` = 75 |
| `GAConsumeBossTentacleSlamEmerge` (7404) | 7409 | 1.0 | 0.0 | `skill_physical_damage_%_to_convert_to_lightning` = 75 |
| `GSConsumeBossDisintegrateBeamTriggered` (7382) | 7387 | 6.0 | 0.05000000074505806 | `shock_minimum_damage_taken_increase_%` = 30<br>`active_skill_area_of_effect_radius_+%_final` = 50 |
| `GAConsumeBossTentacleSlamSmall` (7401) | 7406 | 1.0 | 0.0 | `skill_physical_damage_%_to_convert_to_lightning` = 75 |
| `KalguurAdmiralGeyserDamage` (12502) | 12436 | 2.0 | 0.03999999910593033 | `chill_minimum_slow_%` = 25<br>`active_skill_chill_duration_+%_final` = 100<br>`monster_penalty_against_minions_damage_+%_final_vs_player_minions` = -50 |

### Implicit (flag) stats on the same stat sets

| GrantedEffect | implicit stats |
|---|---|
| `MeleeAtAnimationSpeedUnique` | `skill_can_fire_arrows`, `skill_can_fire_wand_projectiles`, `action_attack_or_cast_time_uses_animation_length`, `projectile_uses_contact_position`, `use_scaled_contact_offset` |
| `GSConsumeBossDisintegrateBeam` | `is_area_damage`, `action_attack_or_cast_time_uses_animation_length`, `always_shock`, `apply_gauntlet_ruin_on_hit` |
| `SSMAtlasInvadersConsumeBossTentacles` | `summoned_monsters_are_minions`, `monster_no_drops_or_experience`, `minion_dies_when_parent_dies`, `minion_dies_when_parent_deleted` |
| `EASConsumeBossBonked` | `action_attack_or_cast_time_uses_animation_length` |
| `GSConsumeBossDashSlam` | `is_area_damage`, `always_shock`, `apply_gauntlet_ruin_on_hit` |
| `GSConsumeBossSlam` | `is_area_damage`, `action_attack_or_cast_time_uses_animation_length`, `apply_gauntlet_ruin_on_hit` |
| `ConsumeBossDoomLaser` | `is_area_damage`, `infinite_skill_effect_duration`, `cannot_stun` |
| `SSMAtlasInvadersConsumeBossMegaTentacles` | `summoned_monsters_are_minions`, `monster_no_drops_or_experience`, `minion_dies_when_parent_dies`, `minion_dies_when_parent_deleted` |
| `GAConsumeBossTentacleSlam` | `is_area_damage` |
| `GSTangleUltimateNuke` | `is_area_damage`, `always_shock`, `always_freeze`, `cannot_be_blocked_or_dodged_or_suppressed` |
| `GAConsumeBossTentacleSlamRetract` | `is_area_damage`, `cannot_stun`, `apply_gauntlet_ruin_on_hit` |
| `GAConsumeBossTentacleSlamEmerge` | `is_area_damage`, `apply_gauntlet_ruin_on_hit` |
| `GSConsumeBossDisintegrateBeamTriggered` | `is_area_damage`, `action_attack_or_cast_time_uses_animation_length`, `always_shock` |
| `GAConsumeBossTentacleSlamSmall` | `is_area_damage` |

Reading of the flags: `apply_gauntlet_ruin_on_hit` on the beam / dash slam / slam / tentacle slams means those hits apply Gauntlet Ruin; `always_shock` on the beam and the dash slam means they always shock; `always_freeze` + `cannot_be_blocked_or_dodged_or_suppressed` on `GSTangleUltimateNuke` makes the ultimate unblockable (all `read-in-build`).

### Per-level rows: there is none

`GrantedEffectStatSetsPerLevel` holds **exactly one row per Eater stat set** - `GemLevel=1`, `BaseMultiplier=0`, `DamageEffectiveness=0`. Verified for stat sets 7386, 7397, 12142, 7407 (`read-in-build`). Consequence: the skill does not scale by level; `BaseEffectiveness` on `GrantedEffectStatSets` is the complete damage factor. `SpellCritChance` on that single row is **500** for the beam (7386) and the ultimate nuke (7407), **0** for the slam (7397); `AttackCritChance` is 0 everywhere. How 500 renders in percent is not established here - report as the raw table value.

## 4. Derived numbers

### 4.1 Raw table values used

| level | DefaultMonsterStats._row | Damage | MonsterLife | Armour | Evasion | Accuracy | AilmentThreshold |
|---|---|---|---|---|---|---|---|
| 84 | 84 | 821.72998046875 | 16265 | 99834 | 8120 | 538 | 16265 |
| 83 | 83 | 782.9400024414062 | 15319 | 92477 | 7860 | 518 | 15319 |

(`DefaultMonsterStats`, `read-in-build`; matched on `DisplayLevel`.)

| level | MonsterMapBossDifficulty._row | BossLifePercentIncrease | BossDamagePercentIncrease | BossAilmentPercentDecrease |
|---|---|---|---|---|
| 84 | 84 | **2046** | 0 | -53 |
| 83 | 83 | **1864** | 0 | -53 |

(`MonsterMapBossDifficulty`, `read-in-build`. `BossDamagePercentIncrease` is **0** at both levels - all of the boss's damage comes from `DamageMultiplier` and `BaseEffectiveness`, not from this table.)

### 4.2 Life

```
life = MonsterLife(level) x LifeMultiplier/100 x (1 + BossLifePercentIncrease(level)/100)
     LifeMultiplier          = 1400  (MonsterVarieties._row=9590)
```

| level | MonsterLife | ×LifeMultiplier/100 | boss life factor | life |
|---|---|---|---|---|
| 84 | 16265 | 16265 × 14 = **227710.0** | 1 + 2046/100 = **21.46** | **4,886,657** |
| 83 | 15319 | 15319 × 14 = **214466.0** | 1 + 1864/100 = **19.64** | **4,212,112** |

Worked, level 84: `16265 x 14 x 21.46 = 4,886,656.6` (`DefaultMonsterStats` DisplayLevel 84 + `MonsterMapBossDifficulty` MapLevel 84 + `MonsterVarieties` row 9590, `read-in-build`).

Ailment threshold, same shape (the formula the task did not fix - flagged as my reading, not verified against the server):

- level 84: `16265 (DefaultMonsterStats.AilmentThreshold) x 294/100 (MonsterVarieties.AilmentThreshold) x (1 + -53/100) (BossAilmentPercentDecrease)` -> **22,475**
- level 83: `15319 (DefaultMonsterStats.AilmentThreshold) x 294/100 (MonsterVarieties.AilmentThreshold) x (1 + -53/100) (BossAilmentPercentDecrease)` -> **21,168**

### 4.3 Damage per hit

```
damagePerHit = DefaultMonsterStats.Damage(level) x DamageMultiplier/100 x BaseEffectiveness
             DamageMultiplier = 300    (MonsterVarieties._row=9590)
```

Level **84** (`DefaultMonsterStats.Damage = 821.72998046875`) and level 83 (`782.9400024414062`), both `read-in-build`; `×300/100 = ×3` at both levels.

**`BaseEffectiveness` is only a damage factor where the skill actually deals damage** - it is a stat-set field, not a hit table, so a summon or an event driver also carries one. The role column below comes from `ActiveSkills.Id` (`read-in-build`) and says which rows the number is meaningful for.

| GrantedEffects.Id | ActiveSkills.Id | role | BaseEff | dmg/hit @84 | dmg/hit @83 |
|---|---|---|---|---|---|
| `GSTangleUltimateNuke` _ultimate nuke_ | `geometry_spell` | damaging | 10.0 | **24,651.9** | 23,488.2 |
| `GSConsumeBossDisintegrateBeam` _beam_ | `geometry_spell` | damaging | 6.0 | **14,791.1** | 14,092.9 |
| `GSConsumeBossDisintegrateBeamTriggered` _beam, triggered repeat_ | `geometry_spell` | damaging | 6.0 | **14,791.1** | 14,092.9 |
| `GSConsumeBossSlam` _slam_ | `geometry_spell` | damaging | 5.550000190734863 | **13,681.8** | 13,036.0 |
| `GSConsumeBossDashSlam` _dash slam_ | `geometry_spell` | damaging | 5.099999904632568 | **12,572.5** | 11,979.0 |
| `ConsumeBossDoomLaser` _doom laser_ | `single_ground_laser` | damaging | 1.149999976158142 | **2,835.0** | 2,701.1 |
| `DTTConsumeBossDash` | `dash_to_target` | dash; the damage is the slam it triggers | 1.0 | **_(n/a)_** | _(n/a)_ |
| `DTTConsumeBossDashSlam` | `dash_to_target` | dash; the damage is the slam it triggers | 1.0 | **_(n/a)_** | _(n/a)_ |
| `EASConsumeBossOmegaTentacles` | `empty_action_spell` | **event driver** - no direct damage | 1.0 | **_(n/a)_** | _(n/a)_ |
| `GTConsumeBossTentacleDonut` | `geometry_trigger` | damaging | 1.0 | **2,465.2** | 2,348.8 |
| `SSMAtlasInvadersConsumeBossTentacles` | `summon_specific_monsters_on_target` | **summon** - no direct damage | 1.0 | **_(n/a)_** | _(n/a)_ |
| `EASConsumeBossBonked` | `empty_action_spell` | **event driver** - no direct damage | 1.0 | **_(n/a)_** | _(n/a)_ |
| `SSMAtlasInvadersConsumeBossMegaTentacles` | `summon_specific_monsters_on_target` | **summon** - no direct damage | 1.0 | **_(n/a)_** | _(n/a)_ |
| `GTConsumeBossTentaclePattern1` | `geometry_trigger` | damaging | 1.0 | **2,465.2** | 2,348.8 |
| `GTConsumeBossTentaclePattern2` | `geometry_trigger` | damaging | 1.0 | **2,465.2** | 2,348.8 |
| `GTConsumeBossTentaclePattern3` | `geometry_trigger` | damaging | 1.0 | **2,465.2** | 2,348.8 |
| `GTConsumeBossTentaclePattern4` | `geometry_trigger` | damaging | 1.0 | **2,465.2** | 2,348.8 |
| `GTConsumeBossTentaclePattern5` | `geometry_trigger` | damaging | 1.0 | **2,465.2** | 2,348.8 |
| `SOConsumeBossBigTentacle` | `spawn_object` | **spawn object** - no direct damage | 1.0 | **_(n/a)_** | _(n/a)_ |
| `GAConsumeBossTentacleSlam` _tentacle slam_ | `geometry_attack` | damaging | 1.0 | **2,465.2** | 2,348.8 |
| `EASConsumeBossSummonStalkerOrbs` | `empty_action_spell` | **event driver** - no direct damage | 1.0 | **_(n/a)_** | _(n/a)_ |
| `SOConsumeBossBigTentacle2` | `spawn_object` | **spawn object** - no direct damage | 1.0 | **_(n/a)_** | _(n/a)_ |
| `GAConsumeBossTentacleSlamRetract` _tentacle slam retract_ | `geometry_attack` | damaging | 1.0 | **2,465.2** | 2,348.8 |
| `GAConsumeBossTentacleSlamEmerge` _tentacle slam emerge_ | `geometry_attack` | damaging | 1.0 | **2,465.2** | 2,348.8 |
| `GTConsumeBossTentacleDonutUber` | `geometry_trigger` | damaging | 1.0 | **2,465.2** | 2,348.8 |
| `GTConsumeBossTentaclePatternUber` | `geometry_trigger` | damaging | 1.0 | **2,465.2** | 2,348.8 |
| `SOConsumeBossBigTentacleUber` | `spawn_object` | **spawn object** - no direct damage | 1.0 | **_(n/a)_** | _(n/a)_ |
| `GTConsumeBossTentacleRuckusUber` | `geometry_trigger` | damaging | 1.0 | **2,465.2** | 2,348.8 |
| `EASConsumeBossUberBeam` _uber beam driver_ | `empty_action_spell` | **event driver** - no direct damage | 1.0 | **_(n/a)_** | _(n/a)_ |
| `GAConsumeBossTentacleSlamSmall` _small tentacle slam_ | `geometry_attack` | damaging | 1.0 | **2,465.2** | 2,348.8 |

The dash pair `DTTConsumeBossDash` / `DTTConsumeBossDashSlam` both sit at BaseEffectiveness 1.0 on `dash_to_target`; the dash itself is movement and the damage lands through the slam it chains into (`GSConsumeBossDashSlam`, BaseEffectiveness 5.1), so I do not book a hit number for either dash row.

So the swing from 83 to 84 is exactly the ratio of `DefaultMonsterStats.Damage` (821.73 / 782.94 = 1.0496) - `BossDamagePercentIncrease` is 0 at both levels.

Between beam and slam at 84:

- **beam** `GSConsumeBossDisintegrateBeam`: BaseEffectiveness **6.0** -> **14,791**. Also on `GSConsumeBossDisintegrateBeamTriggered` (same 6.0), so the triggered repeats hit for the same amount.
- **slam** `GSConsumeBossSlam`: BaseEffectiveness **5.55** -> **13,682**. The dash slam `.GSConsumeBossDashSlam` is separate at 5.1 -> **12,572**.

Read this as **one hit of each skill**, before armour and before the player's own resistances/mitigation. The DoomLaser's BaseEffectiveness is only 1.15 but it is a *repeating* ground laser with `base_secondary_skill_effect_duration = 2500` ms, so its total is duration-bounded, not single-hit. `EASConsumeBossUberBeam` shows BaseEff 1.0 because it is an `empty_action_spell` (an event driver) - the actual uber beam damage rides on the beam stat set it triggers, not on its own 1.0.

## 5. Defence

`MonsterTypes._row = 3115` (`AtlasInvadersConsumeBoss`), `read-in-build`: Accuracy 100, Armour 0, Evasion 0, EnergyShield 100, DamageSpread 0, Resistances -> `MonsterResistances._row` 36.

`MonsterResistances._row = 36` (`MapBossSuper`), `read-in-build`:

| tier | Fire | Cold | Lightning | Chaos |
|---|---|---|---|---|
| Normal | 15 | 15 | 15 | 7 |
| Cruel | 30 | 30 | 30 | 20 |
| Merciless | 50 | 50 | 50 | 30 |

Which tier applies is **not decided by any table I read** - there is no column in `MonsterVarieties` or `MonsterTypes` selecting Normal/Cruel/Merciless, so at minimum the tier is chosen by the server's area/difficulty rules, not by client data. Reported raw.

### How `MonsterTypes.Armour` / `Accuracy` / `Evasion` apply

They read as **percentages of the `DefaultMonsterStats` row of the same level** (separate columns, so they cannot be absolute values). For this boss the multipliers are **0 / 100 / 0**, which makes the reading untested-but-consistent: armour and evasion are 0 whatever the base, and accuracy is either 100% of the base or the literal 100. I am **not** able to prove it from tables alone - marked unverified.

| quantity | MonsterTypes raw | DefaultMonsterStats @84 | if raw is % | if raw is absolute |
|---|---|---|---|---|
| accuracy | 100 | 538 | 538.0 | 100 |
| armour | 0 | 99834 | 0.0 | 0 |
| evasion | 0 | 8120 | 0.0 | 0 |
| energy shield | 100 | _no column_ | - | - |

**Energy shield is an empty join and that is a finding:** `MonsterTypes.EnergyShield = 100` but `DefaultMonsterStats` has **no EnergyShield column** in this build (columns are Damage, Evasion, Accuracy, MonsterLife, Experience, MinionLife, Armour, Difficulty, MinionDamage, AltLife1/2, AltDamage1/2, EvasiveEvasion, AilmentThreshold, MonsterPhysConversionMulti). So the ES base cannot be resolved from the client tables. Also note `MonsterTypes._row 3115` says `IsPlayerMinion = 0` and `DamageSpread = 0` (`read-in-build`).

`MonsterSegmentsKey` is NULL for both bosses, so there is **no** `MonsterSegments` row to resolve: the Eater is one hitbox with one resistance row, not a segmented multi-part boss. `MonsterArmoursKey` is likewise NULL, so there is no `MonsterArmours` row either.

## 6. Projectiles and mortars

The three projectile-definition tables hold **no Eater entry at all** (`MonsterProjectileAttack` 197 distinct Ids, `MonsterProjectileSpell` 294, `MonsterMortar` 232 - none matches a `ConsumeBoss*` monster, `read-in-build`).

| table | distinct Id rows | Eater entries |
|---|---|---|
| `MonsterProjectileAttack` | 197 | **none** |
| `MonsterProjectileSpell` | 294 | **none** |
| `MonsterMortar` | 232 | **none** |

No skill in the boss kit fires a `MonsterProjectile*` projectile and none is a `MonsterMortar`. The kit is built out of **area geometry** and one ground laser:

| skill | ActiveSkills.Id | ActionType | class |
|---|---|---|---|
| `MeleeAtAnimationSpeedUnique` | `melee` | Melee | melee |
| `DTTConsumeBossDash` | `dash_to_target` | DashToTarget | dash |
| `DTTConsumeBossDashSlam` | `dash_to_target` | DashToTarget | dash |
| `GSConsumeBossDisintegrateBeam` | `geometry_spell` | GeometrySpell | area geometry (slam/nova) - geometry_spell |
| `EASConsumeBossOmegaTentacles` | `empty_action_spell` | EmptyActionSpell | empty action (event driver) |
| `GTConsumeBossTentacleDonut` | `geometry_trigger` | GeometryTrigger | area geometry (slam/nova) - geometry_trigger |
| `SSMAtlasInvadersConsumeBossTentacles` | `summon_specific_monsters_on_target` | SummonSpecificMonsters | summon |
| `EASConsumeBossBonked` | `empty_action_spell` | EmptyActionSpell | empty action (event driver) |
| `GSConsumeBossDashSlam` | `geometry_spell` | GeometrySpell | area geometry (slam/nova) - geometry_spell |
| `GSConsumeBossSlam` | `geometry_spell` | GeometrySpell | area geometry (slam/nova) - geometry_spell |
| `ConsumeBossDoomLaser` | `single_ground_laser` | SingleGroundLaser | beam (ground laser) |
| `SSMAtlasInvadersConsumeBossMegaTentacles` | `summon_specific_monsters_on_target` | SummonSpecificMonsters | summon |
| `GTConsumeBossTentaclePattern1` | `geometry_trigger` | GeometryTrigger | area geometry (slam/nova) - geometry_trigger |
| `GTConsumeBossTentaclePattern2` | `geometry_trigger` | GeometryTrigger | area geometry (slam/nova) - geometry_trigger |
| `GTConsumeBossTentaclePattern3` | `geometry_trigger` | GeometryTrigger | area geometry (slam/nova) - geometry_trigger |
| `GTConsumeBossTentaclePattern4` | `geometry_trigger` | GeometryTrigger | area geometry (slam/nova) - geometry_trigger |
| `GTConsumeBossTentaclePattern5` | `geometry_trigger` | GeometryTrigger | area geometry (slam/nova) - geometry_trigger |
| `DoLiterallyNothing` | `do_nothing` | DoNothing | no-op (animation driver) |
| `SOConsumeBossBigTentacle` | `spawn_object` | SpawnObject | spawn object |
| `GAConsumeBossTentacleSlam` | `geometry_attack` | GeometryAttack | area geometry (slam/nova) - geometry_attack |
| `EASConsumeBossSummonStalkerOrbs` | `empty_action_spell` | EmptyActionSpell | empty action (event driver) |
| `SOConsumeBossBigTentacle2` | `spawn_object` | SpawnObject | spawn object |
| `GSTangleUltimateNuke` | `geometry_spell` | GeometrySpell | area geometry (slam/nova) - geometry_spell |
| `GAConsumeBossTentacleSlamRetract` | `geometry_attack` | GeometryAttack | area geometry (slam/nova) - geometry_attack |
| `GAConsumeBossTentacleSlamEmerge` | `geometry_attack` | GeometryAttack | area geometry (slam/nova) - geometry_attack |
| `GTConsumeBossTentacleDonutUber` | `geometry_trigger` | GeometryTrigger | area geometry (slam/nova) - geometry_trigger |
| `GTConsumeBossTentaclePatternUber` | `geometry_trigger` | GeometryTrigger | area geometry (slam/nova) - geometry_trigger |
| `SOConsumeBossBigTentacleUber` | `spawn_object` | SpawnObject | spawn object |
| `GTConsumeBossTentacleRuckusUber` | `geometry_trigger` | GeometryTrigger | area geometry (slam/nova) - geometry_trigger |
| `EASConsumeBossUberBeam` | `empty_action_spell` | EmptyActionSpell | empty action (event driver) |
| `GSConsumeBossDisintegrateBeamTriggered` | `geometry_spell` | GeometrySpell | area geometry (slam/nova) - geometry_spell |
| `GAConsumeBossTentacleSlamSmall` | `geometry_attack` | GeometryAttack | area geometry (slam/nova) - geometry_attack |

**Beam / laser** are `single_ground_laser` (`ConsumeBossDoomLaser`) and the `GSConsumeBossDisintegrateBeam*` pair. Their beam visuals are in `MiscBeams`: `ConsumeBossDoomLaserBeam` (row 509, MiscAnimated 6453) and `ConsumeBossDoomLaserPulseBeam` (row 510, MiscAnimated 6454), both with `__col2 = 1000.0` and `__col4 = 4` (`read-in-build`).

**Slams** are `geometry_attack` / `geometry_spell`; tentacle donuts and pattern volleys are `geometry_trigger`. Everything that looks like a barrage (patterns 1-5, donut, ruckus) is a geometry trigger sequence, not a projectile - the client never asks for a projectile row.

## 7. Summon graph

The summon link is the constant stat **`alternate_minion`**, whose value is a `SummonedSpecificMonsters.Id` (**not** `._row`; verified: value 590 -> `_row` 573 -> `ConsumeBossTentacle`; value 608 -> `_row` 591 -> `ConsumeBossSkyscraperTentacle_`). `SummonedSpecificMonsters.Id` is unique across all 677 rows, so the lookup is unambiguous.

| summoning skill | mechanism | target monster | count | radius |
|---|---|---|---|---|
| `SSMAtlasInvadersConsumeBossTentacles` | stat alternate_minion -> SummonedSpecificMonsters.Id | `Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBossTentacle` | 1 | -90% |
| `SSMAtlasInvadersConsumeBossMegaTentacles` | stat alternate_minion -> SummonedSpecificMonsters.Id | `Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBossSkyscraperTentacle_` | 1 | -99% |
| _(none - spawner actor)_ | TableMonsterSpawners.SpawnsMonsters (`Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBossStalkerOrbSpawner`) | `Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBossStalkerOrb` | - | - |

Full detail (`read-in-build`):

- `SSMAtlasInvadersConsumeBossTentacles` (GE 3608, stat set 3617): constant stats `number_of_monsters_to_summon = 1`, `alternate_minion = 590`, `summon_specific_monsters_radius_+% = -90`; implicit `summoned_monsters_are_minions`, `monster_no_drops_or_experience`, `minion_dies_when_parent_dies`, `minion_dies_when_parent_deleted`. Summons `ConsumeBossTentacle` (`MonsterVarieties` row 9592).
- `SSMAtlasInvadersConsumeBossMegaTentacles` (GE 3626, stat set 3635): same shape, `alternate_minion = 608`, radius -99 -> `ConsumeBossSkyscraperTentacle_` (row 9593, name **Giant Tentacle**, ObjectSize 3, ModelSizeMultiplier 200).
- `EASConsumeBossSummonStalkerOrbs` (GE 8271, stat set 8263) has **no constant and no implicit stat at all** and its cooldown is 20000 ms (`GrantedEffectsPerLevel`) - the tables give no monster reference for the orbs from this skill.
- The stalker orb spawn path that *does* exist in the tables: `TableMonsterSpawners._row 2691`, `Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBossStalkerOrbSpawner`, `SpawnsMonsters = [9594]`, `AreaLevel = 1`, `Script1 = IfState( permanent, 1, { triggerer.SetStateTo( permanent, 1 ); } ); triggerer.DoAction( Emerge );` - an actor-based spawner, not a `SummonedSpecificMonsters` row.
- `EASConsumeBossOmegaTentacles` (GE 8269) - the mega-tentacle/omega event - also carries no constant stat, so no monster reference either.

The stalker orbs themselves run `DoLiterallyNothing` (GE 11442) plus `CGEConsumeBossOrbDrippings` (GE 5739): `monster_cast_ground_effect`, implicit `infinite_skill_effect_duration`, constant `ground_lightning_art_variation = 5` and `active_skill_area_of_effect_radius_+%_final = -50` (`read-in-build`). The two tentacle variants run melee slaps with `skill_physical_damage_%_to_convert_to_lightning = 75` (GE 596/597 for `ConsumeBossTentacle`; GE 8270 `EASConsumeBossOmegaTentacleSlam` for the Giant Tentacle).

## 8. Findings - empty joins and things that are not there

- Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBossStalkerOrbElderGAUNTLET_ (MonsterVarieties row 9595) is targeted by no SummonedSpecificMonsters row and by no TableMonsterSpawners row -> the client tables carry no summon link for it
- Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBossStalkerOrbUberMaps__ (MonsterVarieties row 9597) is targeted by no SummonedSpecificMonsters row and by no TableMonsterSpawners row -> the client tables carry no summon link for it
- Metadata/Monsters/AtlasInvaders/ConsumeMonsters/PrimordialAltarBossTentacle (MonsterVarieties row 9596) is targeted by no SummonedSpecificMonsters row and by no TableMonsterSpawners row -> the client tables carry no summon link for it
- MonsterProjectileAttack has no row whose Id matches an Eater monster (0 entries)
- MonsterProjectileSpell has no row whose Id matches an Eater monster (0 entries)
- MonsterMortar has no row whose Id matches an Eater monster (0 entries)

Additional negatives worth recording:

- `GrantedEffects.StatSet2` is the **empty list** on every Eater granted effect, so each skill has exactly one stat set - there is no alternate/hard-mode stat set inside the granted effect (`read-in-build`).
- `ActiveSkills.DisplayedName` is the **empty string** on all of these monster skills - there is no user-facing skill name for the Eater's abilities in the client tables. The names in this document are the `GrantedEffects.Id` values.
- `MonsterVarieties.MonsterSegmentsKey` and `MonsterArmoursKey` are NULL on all 8 variants.
- `MonsterProjectileAttack` / `MonsterProjectileSpell` / `MonsterMortar`: no Eater entry.
- No `SummonedSpecificMonsters` or `SummonedSpecificMonstersOnDeath` row targets `ConsumeBossStalkerOrbElderGAUNTLET_` (9595), `ConsumeBossStalkerOrbUberMaps__` (9597) or `PrimordialAltarBossTentacle` (9596); the last one runs only `MeleeAtAnimationSpeed` (GE 407) and is the altar boss's tentacle, not the Eater's.

