# The Shaper

The Atlas pinnacle boss (`MonsterVarieties 5276` `Metadata/Monsters/AtlasBosses/TheShaperBoss`, "The Shaper's Realm",
area level 84), and the Shaper that stands beside the Elder in the Uber Elder arena (`5281`
`TheShaperBossUberElder`). This page records what the client data says about the fight, what the Gateway models
today, and what is still open. It is the reference for `Modules/Core/Game/Monster/ShaperFight.cs` and
`AtlasBosses.cs`.

All numbers below are read from the 3.29.3c client: the tables through `data/client.db` (one table per client
`.dat`), the metadata through the game's `Content.ggpk`. The extraction commands and the raw dumps are in
[the preparation bundle](#sources).

## Entry and the arena

`WorldAreas 1255` `MapWorldsShapersRealm` ("The Shaper's Realm"): area level 84, `IsMapArea` and `IsUniqueMapArea`,
`Bosses_MonsterVarietiesKeys` **[5276]**, `ModsKeys` [7490], `TopologiesKeys` [1574], `FirstEntry_NPCsKey`
`Metadata/NPC/Shaper` (the Shaper speaks on entry), `EndQuestFlags` [59]. The boss is placed by that area row, **not by a
pack**: `MonsterPacks` has no row for this area and no row names a Shaper variety in `BossMonster_MonsterVarietiesKeys`.
`WorldAreas 1297` `MapWorldsElderArenaUber` carries the same name and level and holds the Uber Elder pair
(`Bosses_MonsterVarietiesKeys` [6384, 5281]).

The arena's middle marker is `Metadata/MiscellaneousObjects/ArenaMiddle` (the Shaper's own
`Metadata/Monsters/AtlasBosses/TheShaper/ArenaMiddle` is the same object). Both are `server_only = true`: there is no
client object, only a cell the server reads — the Gateway's `ArenaBossFight.ArenaCentre` looks it up by that path.

The realm's terrain is `metadata/terrain/endgame/mapatlasshaper` (one `bossarenas/<boss>/rooms/boss.arm` per boss and
the gauntlet rooms). **No `.ais` file exists in the client archive** (0 of 1,245,702 paths), so the Shaper's AI is not
in the game data: his behaviour has to come from the tables and the art below.

## Forms and statistics

| row | Id | kit | life × | damage × | boss bar |
|---|---|---|---|---|---|
| 5276 | `TheShaperBoss` | 481, 6093, 6106, 6089, 6092, 6091, 6090, 6111, 3429, 6112, 6113, 6114 | 2560 | 200 | yes |
| 5277 | `TheShaperBossStandalone` | 481, 6093, 6106, 6091, 3429, 3571 | 2560 | 200 | no |
| 5279 | `TheShaperBossGauntlet` | the 5276 kit + 3684 | 2560 | 200 | yes |
| 5280 | `TheShaperBossElder` | — | 2560 | 200 | no |
| 5281 | `TheShaperBossUberElder` | 481, 6093, 6106, 6091, 6090, 6111, 6802, 6115 | 1648 | 200 | yes |
| 5283–5287 | the fragments (beam / projectiles / ambush / melee only) | one effect each | 2560 | 200 | no |
| 10307 | `UberMapShaperDaemon` | 6094, 6107, 6091 | 2560 | 200 | no |

At level 84, the way the Gateway computes it (`MonsterCatalog.BaseLife`, `MapBossScaling`, `Monsters.cs`):

- life = `DefaultMonsterStats` 16265 × 2560 / 100 = 416,384 → × 22.63 (map boss: `MonsterMapBossDifficulty` 2046 % +
  `MonsterMapDifficulty` 117 %) = 9,422,770 → × 7.98 (unique rarity `MonsterUnique2` +698 %) = **75,193,704**
- hit = `DefaultMonsterStats.Damage` 821.73 × 200 / 100 × 1.755 s = 2,884 ± 20 % → × 1.16 (map damage +16 %) =
  **2,676 – 4,015**
- the Uber row (5281) has life ×1648 → **48,405,911**
- `AtlasUberMonsterLifeScalingPerLevel` (level 84: `MoreLife` 275) exists but nothing in the server reads it.

His mods: `MonsterMapBoss` (4134), `CannotBeSlowedBelowValueBosses` (4686), `StunRepeatImmunityMapBossSuper` (23585,
no stun while stunned and none for 4 s after), `PinnacleAtlasBoss` (32441), `MonsterDroppedItemsInfluenceShaperBoss`
(33057) and, as a special mod, `ImmuneToKnockback` (7475). The fragments and the Uber Elder row carry
`MonsterNoDropsOrExperience` (6883) instead.

## The kit

`GrantedEffects` → `ActiveSkills` → `ActionTypes` → `GrantedEffectStatSets(PerLevel)`. The per-level rows are picked by
`PlayerLevelReq`, not by gem level: the level-84 fight reads the row with `PlayerLevelReq` 84, and the Uber tier is the
row with 85 (6112-6114 have both; 6120-6123 only the 85 row).

| effect | skill | action type | cast | what the data says |
|---|---|---|---|---|
| 481 `ShaperMelee` | `melee` | `Melee` | 1000 ms | the default attack: +33 % final attack speed, no damage stat of its own (the monster's default hit) |
| 6093 `AtlasBossCelestialBeam` | `shaper_beam` ("Shaper's Ire") | `ShaperBeam` | 1000 ms | `base_skill_effect_duration` 3000 ms; damage per minute: fire 323,067, cold 264,915, lightning 365,066 (**15,884/s**) |
| 6106 `AtlasBossAcceleratingProjectiles` | `shaper_projectile` ("Shaper's Despair") | `ShaperProjectile` | 1400 ms | the three orbs of `Metadata/Projectiles/ShaperProjectile` (row 220: speed 5, collision radius 4); cold **5,639 – 8,459** a hit, always pierce, 25 % cold penetration, 5 % spell crit |
| 6089 `AtlasBossRetreat` | `shaper_banish_zana` | `ShaperBanishZana` | 2000 ms | empty stat set: the blink away, no damage |
| 6091 `AtlasBossFlickerSlam` | `shaper_teleport_slam` ("Shaper's Devastation") | `ShaperTeleportSlam` | 2000 ms | `is_area_damage`, +200 % final skill damage, −50 % final attack speed; the hit is the monster's default hit |
| 6111 `AtlasBulletHell` | `shaper_bullet_hell` | `ShaperBulletHell` | 5000 ms | the ring of `ShaperBulletHellProjectile` (row 223: 375 units/s, radius 3): the same cold 5,639 – 8,459 a hit, `projectiles_nova`, `number_of_additional_projectiles` **11** (so twelve in the ring, as the server flies them), 25 % cold penetration |
| 6090 `AtlasBossPortalWarp` | `shaper_open_portal` | `ShaperOpenPortal` | 2000 ms | `base_skill_effect_duration` **25 000 ms** (the portal stands for 25 s) |
| 6092 `AtlasBossTeleportPlayer` | `shaper_banish_player` | `ShaperBanishPlayer` | 1000 ms | empty stat set: the mechanic has no numbers in the tables |
| 3429 `ShaperSummonFragment` | `summon_specific_monsters_on_self` | `SummonSpecificMonsters` | 1000 ms | summon count 1 (2 at PlayerLevelReq 85), radius +120 %, `summoned_monsters_are_minions`, `monster_no_drops_or_experience`; target variety not established (SSM Id 194 has no MonsterVarietiesKey) |
| 3571 `SSMStandaloneShaperAnomaly` | `summon_specific_monsters_on_self` | `SummonSpecificMonsters` | 1000 ms | the standalone variant's summon |
| 3684 `SSMShaperGauntletMiniboss` | `summon_specific_monsters_on_target` | `SummonSpecificMonsters` | 1000 ms | the gauntlet's summon, on the target |
| 6112-6114 `AtlasBulletHellUberPhase1..3` | `shaper_bullet_hell` | `ShaperBulletHell` | 5000 ms | the three Uber bullet-hell phases |
| 6115 `AtlasBulletHellUberElder` | `shaper_bullet_hell` | `ShaperBulletHell` | 5000 ms | the Uber Elder's ring (authored at the 85 tier) |
| 6802 `TeleportShaperUber` | `teleport` | `Teleport` | 1170 ms | the Uber Shaper's blink (the rig's `teleport` clip is 1166 ms) |

The fragments (5283-5287, 10307) each carry one effect of their own: 6094 (beam), 6107 (projectiles), 6108/6109
(projectiles, ambush), 481 (melee).

The buffs that matter: `uber_shaper_immune_buff` (1028) and `uber_elder_immune_buff` (1027) — `base_cannot_be_damaged`,
`base_cannot_be_stunned`, `cannot_die`, `untargetable_by_monster_ai`, `immune_to_curses`,
`immune_to_auras_from_other_entities` — and `shaper_immune` (764). `shaper_beam` (765) is the buff the native beam puts
on the player (`base_fire/cold/lightning_damage_taken_per_minute`), the same numbers the effect's stat set carries.

## Animation: the pools and the clips

`Metadata/Monsters/AtlasBosses/TheShaper/TheShaper.act` maps the **action type** to the rig clip the client plays:

| action type | clip | | action type | clip |
|---|---|---|---|---|
| Melee | `attack1..attack4` (+ `basic_attacks.ao`) | | SpellProjectile | `banish` |
| Channel | `beam` | | SpellProjectileCold | `spellcast2` |
| SpellAreaOfEffect | `teleport` | | SpellBuff | `teleport` |
| **SpellAreaOfEffectCold** | **`beam_start`** (the Celestial Beam) | | Taunt | `taunt` |
| BarrageStart | `bullethell_start` (+ `bullet_hell_cast.ao`) | | GroundSlam | `teleportslam_appear` (+ `teleport_appear.ao`) |
| CastFast | `bullethell` | | Submerge | `teleportslam_disappear` (+ `teleport_disappear.ao`) |
| LongOpen | `portal_open` (the portal warp) | | ChangeToStance2 | `removehood` |
| Dance | `portal_hold` | | Teleport | `teleport` |
| Run / Idle / TakeHit / Block / Death | `run` / `idle` / `flinch` / `flinch` / `death` | | | |

The `.act` pool has a `stance NoHood` block with 20 mappings, and the 61-clip rig has 21 hooded/NoHood pairs. **Nineteen clips have no twin**, including the death and dialogue clips; `Death` maps to the same `death` clip in both stances. `TheShaper.ot` plays `removehood` at the half-health dialogue state, but contains no explicit stance-switch command, so the exact runtime stance transition is not established by that `.ot` alone. The rig (`Art/Models/Monsters/TheShaper/TheShaperBody/rig.amd`) gives the natural clip lengths and contact keyframes:

| clip | length | contact | | clip | length | contact |
|---|---|---|---|---|---|---|
| attack1 / attack3 | 1500 | 466 | | **beam_start** | **2500** | **2500** (the beam lands at the clip's last frame) |
| attack2 | 1500 | 533 | | bullethell | 366 | 332 |
| attack4 | 1500 | 500 | | **bullethell_start** | **3000** | **2866** |
| banish | 1333 | 533 | | portal_open | 1500 | 833 |
| **spellcast2** | **2133** | **433, 966, 1533** (three release points) | | portal_hold | 533 | — (loop) |
| **teleportslam_appear** | **1500** | **800** | | removehood | 5000 | — |
| **teleportslam_disappear** | **1000** | **566** | | phase2_dialogue / _hood | 5000 | — |
| **teleport** | **1166** | **566** | | phase3_dialogue1 / 2 | 4000 / 3000 | — |
| flinch / flinch_long | 500 / 1000 | — | | death | 14000 | remove_collidability@150 |

`TheShaperUberElder.act` is the same except `Death = death_uber` (5033 ms, with `deathUber.ao`).
`TheShaperElderEncounter.act` (the Shaper beside the Elder) has only Melee, LongOpen, Dance, Taunt and the locomotion —
no beam, no bullet hell.

## The object type: the phases

`Metadata/Monsters/AtlasBosses/TheShaper/TheShaper.ot` extends `Metadata/Monsters/AtlasBosses/AtlasBosses` (which
extends `Metadata/Monsters/Monster` and `Metadata/Monsters/BossLifeBar`) and carries:

The server already knows the object type: `object_types` (client table) holds its component list —
`Positioned, Stats, ObjectMagicProperties, BaseEvents, Pathfinding, Buffs, Life, Animated, Inventories, Actor,
Monster, StateMachine, Transitionable, NPC, MinimapIcon, Render, Targetable, Timer` — and
`transitionable_num_states` **13**. So the fight can drive the phases with the message the protocol already has:
`InstanceEntities.TransitionableUpdate(bossId, 12, state)` (component index 12 is `Transitionable`), the call
`DepravedTrinity` already uses for its boss. The map-boss type is the only one with the machine: the standalone type
(`TheShaperStandalone`) merges to eleven components — **no `Transitionable`, no life bar** — and the Uber type
(`TheShaperUber`) has one state. The Shaper's own `.ot` adds:

- `Transitionable { num_states = 13 }` — 1 pre-battle, 2 talking, 3 fighting/banishing, 4 waiting, 5/6/7 talking
  (half health), 8/9 fighting/waiting, 10/11/12 talking (quarter health), 13 fighting;
- `on_transition_to_5`: `ShaperHalfHealthA` + `PlayAnimationByName(removehood)` — **half health drops the hood** (the
  actor changes stance, so every clip after it is a `_nohood` one); `on_transition_to_7`: `ShaperHalfHealthB` +
  `phase2_dialogue`; `on_transition_to_10`: `ShaperQuarterHealthA` + `phase3_dialogue1`; `on_transition_to_12`:
  `ShaperQuarterHealthB` + `phase3_dialogue2`; a `Timer` plays `phase2_dialogue_hood` 7 s after the intro;
- `Stats { set_immune_vaal_lighting_warp = 1 }`, `NPC { marker_enabled = false }`, `MinimapIcon { icon = "NPC" }`
  (hidden on every transition into a fighting state), and `on_construction_complete` adds the effect pack
  `…/TheShaper/possessed_boss/shaper_fx.epk`.

`TheShaperUber.ot` (the Uber Elder arena's Shaper) is a different object type: it extends `Monster` + `BossLifeBar`
directly, has a `StateMachine` block, adds `…/elder_puppet/TheShaper/elder_puppet.epk` on construction and — important
for the server — `Buffs { on_lose_uber_shaper_immune_buff = { SpawnEffect('…/immune_shield/immune_shield_off.ao'); } }`:
**the client plays the shield-off art itself when the immunity buff ends**, so a server that also sends its own
shield-off effect shows it twice.

The fragments are their own object types: `TheShaperFragment.ot` and `TheShaperFragmentUberMap.ot` extend
`AtlasBosses` and carry a **`DiesAfterTime`** component (the fragment expires), and
`TheShaperInfluenceAmbush.ot` is a projectile-like monster (`Positioned { collision_hull_type = "projectile",
blocking = false }`, `base_cannot_be_damaged`, `base_cannot_be_stunned`, `cannot_be_knocked_back`,
`untargetable_by_monster_ai`, `Actor { basic_action = "Emerge" }`, and on the client `targetable = false` with the
rendering disabled on every transition).

### What the client does by itself

- **The life bar** is a separate base type (`Metadata/Monsters/BossLifeBar`) with the shared states
  `boss_life_bar` / `disable_life_bar` / `global_first_aggro`; the server writes those and
  `MonsterVarieties.BossHealthBar` (1 on 5276, 5279, 5281) has to be set, or the static bar never appears.
- **The effect packs** are client-side: `shaper_fx.epk` on construction (and removed on death by the standalone type),
  `elder_puppet.epk` for the Uber variant, `immune_buff.epk`, `shieldup.epk`/`shielddown.epk`, `beam_buff.epk`,
  `minion_death.epk` and `space_ignite.epk`. The packs are UTF-16 scripts: `shieldup.epk` is
  `AttachedObject "<lock>" "…/immune_shield/immune_shield.ao"` (the shield hangs on the boss's **lock** bone),
  `shielddown.epk` the same with `immune_shield_off.ao`, and `immune_buff.epk` attaches `immune_buff.ao` **and**
  `banish_pulse.ao` to every bone (`"*"`).
- **Death is an entity, not a flag**: `TheShaperDeathEffect` (plays `death_ambushed`, 66,333 ms) or
  `TheShaperDeathEscapeEffect` (`death_escape`, 5,500 ms) has to be spawned at the corpse, and Zana needs a shared state
  `enable` for the effect to flip.
- **Two server-only markers** belong to the arena: the middle marker (`arenamiddle.ot`) and the bullet-hell anchor
  (`theshaperbullethell.ot`, `no_serialise = true`); neither is ever sent to a client.
- **The Elder-scene Shaper** has a `beam` shared state (0/1); when it is 1 the client attaches
  `ElderGlyphChannel/rig.ao` by itself.
- The `.act` also carries `movement_speed 337.5` — the actor's movement speed in the action set, which is **not** the
  variety's `MovementSpeed` (20).

## What the client data says, what the Gateway models, and what remains open

These are three separate evidence layers. The GGPK object type describes a 13-state presentation contract, the Wiki describes the encounter's player-facing phase sequence, and the local Gateway has its own current reconstruction.

**The client/Wiki phase sequence has two banishment transitions.** `TheShaper.ot` labels state 3 and state 8 `Fighting / Banishing`, states 4 and 9 `Waiting`, and state 13 only `Fighting`. The same object type plays `ShaperHalfHealthA/B` at states 5/7 and `ShaperQuarterHealthA/B` at 10/12. Poewiki describes the player and Zana being sent to the passageway at 50% and 25%, where the player defeats The Uncreated and The Unshaped. It describes no 75% threshold event. Monster Portal and Bullet Hell are skills, not separate threshold choices. [read-in-build: `TheShaper.ot`, `NPCTextAudio` rows 1337–1341; wiki: The Shaper]

**The current LocalExile Gateway behaves differently.** `AtlasBosses.Phases()` assigns `[75, 50, 25]`, and `ShaperFight.Intermission()` does not branch on `LifePhaseGate.Completed` or `NextPercent`. All three gates currently use the same local intermission: immunity buff and shield art, teleport to the arena centre, then three Bullet Hell waves. This documents the present server implementation, not the native Shaper fight. The implementation and line-by-line comparison are in `artifacts/shaper-report/server-impl.md`.

The local fight currently plays Melee, Beam, a single Volley action, Flicker Slam, and Retreat. It does not implement the client table's Portal (6090), Banish Player (6092), ShaperSummonFragment (3429), Uber-specific effects, or the 13-state `Transitionable` updates. Its three gate values and same-shaped intermissions should not be read as evidence for the original encounter.

**Summon target correction.** `alternate_minion` is resolved through `SummonedSpecificMonsters.Id` (confirmed by `SkillCatalog.LoadSummonedMonsters` and cross-checked against multiple known summons), not by `_row`. For `ShaperSummonFragment` (3429), value 194 resolves to SSM `_row 181`, whose `MonsterVarietiesKey` is NULL and whose `SummonEffect` is 1085 (`ShaperBulletHellTeleport`). The client tables therefore do not establish the summoned monster variety. For standalone effect 3571, value 541 resolves to SSM `_row 524` and `AnomalyStandalone` variety 5254. For Gauntlet effect 3684, value 688 resolves to SSM `_row 671`, also with no `MonsterVarietiesKey` and `SummonEffect` 1085. Targeted searches found no `GameObjectRegister` table in `client.db`, no `client_data_reader` row for `SummonedSpecificMonsters`, and no `GameObjectRegisterKey` definition in the indexed source/scripts; the actual variety pool therefore needs a missing registry definition or server/runtime evidence. [read-in-build: `GrantedEffectStatSets` rows 3438/3580/3693; `SummonedSpecificMonsters` rows 181/524/671; read from code: `SkillCatalog.LoadSummonedMonsters`]

- **Beam hit geometry**：反编译确认 ShaperBeam 的 aim cell 在启动时固定，不持续跟踪玩家（`FUN_141a25890`）；技能 stat set 和 Projectiles 表没有 Beam 宽度 / 最大距离字段。旧的「60 格长 × 两侧 12 格宽」来自未附可复现运行时记录的历史观察，不能再写成客户端表值。当前 LocalExile `InsideBeam` 实际使用半径 7 格的胶囊判定，且没有 30 格施法距离门限（`ShaperFight.cs:129-138, 155-159`）。原始 hitbox 尺寸仍 `not-established`。
- **Shaper Beam / Shaper's Ire**: `GrantedEffects 6093` has `CastTime=1000 ms` and the stat set has `base_skill_effect_duration=3000 ms`; the `TheShaperBody/rig.amd` action clip `beam_start` is naturally 2500 ms with `contact@2500`. These are distinct clocks. The separate beam-effect rig (`CelestialBeam/rig.ao`) has `beam_start` 375 ms, `beam_loopshoot` 958 ms loopnoint and `beam_end` 1958 ms. The clip names `beam_start_01`, `beam_idle_01`, and a 250 ms `beam_end_01` do not occur in this rig. `ShaperBeam` pins its aim cell at cast setup and only nudges it when aim equals the caster cell (`FUN_141a25890`); the exact live playback speed is not established by the table alone. The stat set's three DoT values total about 15,884/s. The current Gateway implementation starts its 3 s exposure immediately and uses a 7-cell capsule, which differs from the native action timing described above; see `artifacts/shaper-report/server-impl.md`.
- **the accelerating projectiles**: three orbs, one per contact of the rig's `spellcast2` (433, 966 and 1533 ms of its
  2133 ms), each from the hand that throws it (the contacts' own positions in the rig). The client's tables hold only a
  pool's first contact, so the other two come from the rig.
- **Flicker Slam / Shaper's Devastation**: the client action pool provides `teleportslam_disappear` (1000 ms, contact@566) and `teleportslam_appear` (1500 ms, contact@800), with `.ao` vanish, appear and ground-slam effects. Stat set 6099 has `is_area_damage`, `active_skill_damage_+%_final=200` and `active_skill_attack_speed_+%_final=-50`, so the 84-tier table describes three times the default hit before other scaling. Static reverse of `ShaperTeleportSlam` shows a contact-event latch (`0x9b8d`, the hash of `contact`) and a square query gated by a stat-pair matrix; its absolute extent depends on runtime values and remains `not-established`. The current Gateway implementation differs: `distance > 14 && distance < 70`, landing search 4–10 cells, circular radius 9, damage scale ×1.4 (`ShaperFight.cs:161-164, 204-213`). Earlier live observations of a visible ring remain useful for describing the art, but they do not prove the native hitbox or its exact radius.
- **Bullet Hell**: ordinary effect 6111 carries `projectiles_nova`, 11 additional projectiles (12 total) and cold damage 5,639–8,459 per projectile. The body rig has `bullethell_start` 3000 ms with `contact@2866`, followed by the looping `bullethell` clip with `contact@332`. Static reverse of `ShaperBulletHell` shows a metered emitter with countdown and distance accumulation, capped by an internal projectile count (`FUN_141babb20`); this is client action logic. The current Gateway emits its 12 projectiles in the same frame because it does not set `SequentialDelay` (`ShaperFight.cs:268-274`, `AtlasBosses.cs:315-316`). The earlier claim of an 83 ms Gateway delay is incorrect.

Open, with what the data adds for each:

0. **Transitionable 未驱动，且服务端阈值与客户端状态结构不一致。** 本地 `AtlasBosses.Phases()` 给 Shaper `[75,50,25]`，三个档位进入同一个 `ShaperFight.Intermission()` 分支；`ShaperFight` 从未发送 `TransitionableUpdate`（协议 `0x2bc`），所以 `.ot` 的 intro、half-health / quarter-health 台词、`removehood` 和 fighting/waiting 状态没有被本地 fight 驱动。客户端 `.ot` 只呈现两组半血/四分之一血对话与两个 `Fighting / Banishing → Waiting` 循环；poewiki 对应 50% 和 25% 两次放逐。两套资料都没有支持「75% 门户阈值」的证据。客户端状态按顺序 1–13 定义，实际服务端该如何逐态同步仍待实现与验证。
1. **The summon target for effect 3429 is not established by the client table.** `alternate_minion=194` indexes `SummonedSpecificMonsters.Id`; that row is `_row 181`, with `MonsterVarietiesKey=NULL` and `SummonEffect=1085` (`MiscAnimated ShaperBulletHellTeleport`, `release_projectile.ao`). It does **not** resolve to variety 5664; 5664 is reached only by incorrectly treating 194 as `_row`. By comparison, effect 3571 value 541 resolves by Id to `AnomalyStandalone` variety 5254. See `artifacts/shaper-report/kit-tables.md` §6.1–6.3.
2. **The player banish (6092)**：`.act` uses the `banish` clip and the client action class does not compute an area or destination. Wiki describes the two passageway trips and their end bosses as The Uncreated / The Unshaped. `ShaperBanish.cs` in this checkout contains a candidate area pool, but the helper is not registered by `GameModule`, so it is not a running implementation.
3. **The portal warp (6090)**：`.act` maps `LongOpen` to `portal_open` (1500 ms, contact@833) and `Dance` to `portal_hold` (533 ms loop). The collector preloads five `MiscObjects` spawners (`TheShaperMonsterSpawner1..5`); their `ZonePortal2` assets are separate objects. The local Gateway does not implement 6090 and does not send an `AnimationUpdate` for a held portal.
4. **Uber data rows (6112–6115, 6802)**：6112–6114 are the level-85 Bullet Hell phases for the solo Uber Shaper; 6115 and 6802 belong to the Shaper in Uber Elder. `MonsterVarieties 5281` does not carry retreat 6089 or player banish 6092. The current local `IsShaper` mapping nevertheless shares the regular `ShaperEffects` array with 5281, an implementation discrepancy documented in `artifacts/shaper-report/server-impl.md`.

Implementation differences to keep visible when extending the fight:

- The body `bullethell_start` clip is 3000 ms with contact@2866, followed by a looping `bullethell` clip. The static client action uses a metered emitter; current Gateway projectiles do not set `SequentialDelay` and are sent in the same frame.
- The rig contains 21 `_nohood` pairs and 19 clips without twins. `Death` uses the same clip in both stances; `Teleport` is absent from the NoHood `.act` block. See `artifacts/shaper-report/anim-clips.md` §2.1.
- `AtlasBosses.SkillsFor` sends effect stats along with a swing, so the client's skill record can supply duration data. The local fight still does not drive the `.ot` Transitionable state machine.
- The client Beam action pins the aim cell and the stat set supplies a 3 s effect duration. The local Gateway starts the exposure immediately and tests a 7-cell capsule.
- The client Slam stat is +200% final skill damage. The local Gateway uses damage ×1.4 and a 9-cell circle.
- The `uber_shaper_immune_buff` off-art callback is in the Uber Elder Shaper object type. Avoid emitting the same shield-off effect twice for that specific entity.

## Static reverse engineering updates (3.29.3c / build 327984)

- The eight Shaper action names are registered by two static-init families into the shared `(HASH16, flag)` map. `FUN_141947300` computes HASH16 from the ActionType name with FNV-1a fold; the displayed registration thunks are not constructors. Constructor sizes and the full collector/vtable/tick evidence are in `artifacts/shaper-report/static-decomp.md`.
- `ShaperBeam` (`FUN_141a25890`) writes its aim cell once and only nudges a degenerate aim that equals the caster cell. Its burn timer is stored at `+0x318`, with a burning flag at `+0x320`. `ShaperTeleportSlam` listens for contact event id `0x9b8d`, whose low 15 bits are the FNV-1a hash of `contact`; the absolute hit extent still depends on runtime values.
- `ShaperOpenPortal` collector preloads five `MiscObjects` rows, 106–110 (`TheShaperMonsterSpawner1..5`). Their object types use the active `ZonePortal2` Kaom/Pit/CityStalker/Spider/Bandit portal assets. This proves five generator resources are loaded; it does **not** by itself establish a five-summon count or a monster roster. The client action has a 25 s lifetime timer. Local Gateway has not implemented effect 6090.
- A structural candidate roster exists but has no table edge: `MonsterVarieties` 5295–5309 are 15 `ShaperMinion` variants (all `Name` prefixed `Shaped`, all carrying `MonsterNoDropsOrExperience` 6883) that split into exactly 5 thematic groups of 3 matching the five portal themes (Kaom / Rooster+Pitbull / CityStalker / Spider / Bandit). No `SummonedSpecificMonsters` row, pack, spawner or `WorldAreas` edge connects them to `TheShaperPortal1..5`, so this is `inferred-from-caller`, not an established roster. See `artifacts/shaper-report/portal-pool-followup.md`.
- The client does load `Data/SummonedSpecificMonsters.dat`: `FUN_141c69860` requests that path. The `client_data_reader` index having zero rows for it is a vocabulary coverage gap, not evidence that the table is unread.
- `SummonedSpecificMonsters.GameObjectRegisterKey` is a spawn-kind discriminator, established from all 677 rows with zero exceptions: `147` = spawn a monster entity (593 rows, every one carrying a non-null `MonsterVarietiesKey`; `key=147 AND MonsterVarietiesKey IS NULL` returns 0 in both directions) and every other value = spawn a non-monster object whose art is the row's `SummonEffect` (`MiscAnimated`). It is a code/server-side generator enum, not a shipped table: `client.db` has no `GameObjectRegister` table, the archive index has zero `*register*.dat`, and the binary has no such loader string. Full derivation and the key→effect table are in `artifacts/shaper-report/gameobject-register.md`.
- Consequences for effects 3429 and 3684: both resolve to rows with `GameObjectRegisterKey=40`, `MonsterVarietiesKey=NULL` and `SummonEffect=1085` (`ShaperBulletHellTeleport`, `bullet_hell/release_projectile/release_projectile.ao`). Under the definition above they generate the Shaper's bullet-hell release/teleport effect object, **not a monster** — which is why no variety could ever be found there. Key 146 (`ShaperTeleportArrive`, `instant_teleport.ao`) belongs to the same Shaper effect family and corroborates the reading. The portal's actual monsters are therefore not specified by these two rows; `TheShaperPortal1..5` (`MiscObjects` 106–110, `server_only`) are generator/art resources only.
- The banish action classes do not select an area or destination cell. `ShaperBanishZana` constructor loads `Metadata/NPC/Shaper` and `NPCTextAudio` id `ShaperBanishRandom` (row 1369); destination selection belongs to server-side area transfer logic.
- Buff row 764 `shaper_immune` maps through `BuffVisuals` row 649 to `TheShaper/immune_buff/immune_buff2.epk`; row 1028 `uber_shaper_immune_buff` maps through visual row 823 to the Elder portal-action `shaper_shield.epk`. `TheShaperUber.ot` has the explicit `on_lose_uber_shaper_immune_buff` shield-off callback; `TheShaper.ot` has no matching Buffs hook, so the solo shield's exact visual binding remains not established.
- `ShaperBanishZana` collector requests buff id `shaper_immune_large`, but that id is absent from this build's `BuffDefinitions`. This is a stale/missing lookup and must not be used as evidence for a live buff.
- `SummonShaperApparition` (GrantedEffects 12580 / ActiveSkills 1879, `Summon Shaper Memory`) is not in `TheShaperBoss` variety 5276's GrantedEffectsKeys. Its description says it consumes Remembrance and summons a Shaper memory that uses one skill. The action class locates `WhisperingNebulaHeld.ao`; it creates/attaches `Metadata/MiscellaneousObjects/TheShaperApparition`, an invulnerable one-life object with `DiesAfterTime`. This is an item-style apparition skill; mapping it to the Wiki's Phase 3 / Uber Shaper clones is not established.

## Sources

- tables: `data/client.db` (`MonsterVarieties`, `WorldAreas`, `GrantedEffects`, `ActiveSkills`, `ActionTypes`,
  `GrantedEffectStatSets(PerLevel)`, `Stats`, `Mods`, `BuffDefinitions`, `Projectiles`, `MonsterTypes`,
  `DefaultMonsterStats`, `MonsterMapBossDifficulty`, `MonsterMapDifficulty`, `MultiPartAchievements`,
  `object_types`);
- metadata and rig: `Client/Content.ggpk` via `F:/LocalExile-RE-Database/scripts/re/ggdump` — the Shaper's `.ot`, `.ao`, `.act`, `.epk` and
  `Art/Models/Monsters/TheShaper/TheShaperBody/rig.amd`;
- the earlier preparation bundle under `artifacts/shaper/` contains the first table and asset extracts. The current
  integrated analysis is in `artifacts/shaper-report/` (`kit-tables.md`, `anim-clips.md`, `static-decomp.md`,
  `wiki.md`, `server-impl.md`, plus machine-readable JSON and extracted GGPK text). The user-facing report is
  [`Shaper_TheShaper_RE_Report.md`](../../../Shaper_TheShaper_RE_Report.md).
- re-extracting from the archive (the prebuilt dumper; `dotnet run` cannot restore packages on this machine):

  ```bash
  # the whole index (1,245,702 paths)
  ./F:/LocalExile-RE-Database/scripts/re/ggdump/bin/Debug/net10.0/GgDump.exe "Client/Content.ggpk" artifacts/shaper plan
  # the Shaper's metadata, effect packs and animation pools
  ./F:/LocalExile-RE-Database/scripts/re/ggdump/bin/Debug/net10.0/GgDump.exe "Client/Content.ggpk" artifacts/shaper/ggpk extract \
    "^metadata/(monsters/atlasbosses/theshaper|effects/spells/monsters_effects/atlasofworldsbosses/theshaper)" \
    "\.(dds|png|bmp|ogg|tga)$" 1
  # the rig (the clip lengths and contact keyframes)
  ./F:/LocalExile-RE-Database/scripts/re/ggdump/bin/Debug/net10.0/GgDump.exe "Client/Content.ggpk" artifacts/shaper/ggpk extract \
    "^art/models/monsters/theshaper/" "\.(smd|sm|dds|ast)$" 1
  ```

  The extracted tree belongs in the repo's GGPK cache (`F:/LocalExile-RE-Database/Tools/re/out/ot/`, path "/" → "_"), where
  `F:/LocalExile-RE-Database/scripts/re/ot_components.py` (`read_text`, `amd_animations`) reads it.
- the code: `Modules/Core/Game/Monster/ShaperFight.cs`, `AtlasBossFight.cs`, `AtlasBosses.cs`,
  `src/GameServer.Gateway/World/MapBossFights.cs`; the live harness is `scripts/dev/boss_test.py --boss shaper`.
