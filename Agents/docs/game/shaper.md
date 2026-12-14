# The Shaper

The Atlas pinnacle boss (`MonsterVarieties 5276` `Metadata/Monsters/AtlasBosses/TheShaperBoss`, "The Shaper's Realm",
area level 84), and the Shaper that stands beside the Elder in the Uber Elder arena (`5281`
`TheShaperBossUberElder`). This page records what the client data says about the fight, what the Gateway models
today, and what is still open. It is the reference for `Modules/Core/Game/Monster/ShaperFight.cs` and
`AtlasBosses.cs`.

All numbers below are read from the 3.29.3c client: the tables through `data/client.db` (one table per client
`.dat`), the metadata through the game's `Content.ggpk`. The data and code surfaces used are listed in
[How this was read](#how-this-was-read).

## Entry and the arena

`WorldAreas 1255` `MapWorldsShapersRealm` ("The Shaper's Realm"): area level 84, `IsMapArea` and `IsUniqueMapArea`,
`Bosses_MonsterVarietiesKeys` **[5276]**, `ModsKeys` [7490], `TopologiesKeys` [1574], `FirstEntry_NPCsKey`
`Metadata/NPC/Shaper` (the Shaper speaks on entry), `EndQuestFlags` [59]. The boss is placed by that area row, **not by a
pack**: `MonsterPacks` has no row for this area and no row names a Shaper variety in `BossMonster_MonsterVarietiesKeys`.
`WorldAreas 1297` `MapWorldsElderArenaUber` carries the same name and level and holds the Uber Elder pair
(`Bosses_MonsterVarietiesKeys` [6384, 5281]).

The arena's middle marker is `Metadata/MiscellaneousObjects/ArenaMiddle` (the Shaper's own
`Metadata/Monsters/AtlasBosses/TheShaper/ArenaMiddle` is the same object). Both are `server_only = true`: there is no
client object, only a cell the server reads — the Gateway's `AtlasBossFight.ArenaCentre` looks it up by that path.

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
- `AtlasUberMonsterLifeScalingPerLevel` (level 84: `MoreLife` 275) is read by the server at `MapAreaStats.cs:277-278`.

His mods: `MonsterMapBoss` (4134), `CannotBeSlowedBelowValueBosses` (4686), `StunRepeatImmunityMapBossSuper` (23585,
no stun while stunned and none for 4 s after), `PinnacleAtlasBoss` (32441), `MonsterDroppedItemsInfluenceShaperBoss`
(33057) and, as a special mod, `ImmuneToKnockback` (7475). The fragments and the Uber Elder row carry
`MonsterNoDropsOrExperience` (6883) instead.

## The kit

`GrantedEffects` → `ActiveSkills` → `ActionTypes` → `GrantedEffectStatSets(PerLevel)`. The per-level rows are picked by
`PlayerLevelReq`, not by gem level: the level-84 fight reads the row with `PlayerLevelReq` 84, and the Uber tier is the
row with 85 (the Uber rows 6112-6115 carry only the 85 row: they map to stat sets 6120-6123, whose per-level rows 46580-46583 each require 85; the effect rows 6120-6123 are unrelated skills).

| effect | skill | action type | cast | what the data says |
|---|---|---|---|---|
| 481 `ShaperMelee` | `melee` | `Melee` | 1000 ms | the default attack: +33 % final attack speed, no damage stat of its own (the monster's default hit) |
| 6093 `AtlasBossCelestialBeam` | `shaper_beam` ("Shaper's Ire") | `ShaperBeam` | 1000 ms | `base_skill_effect_duration` 3000 ms; damage per minute: fire 323,067, cold 264,915, lightning 365,066 (**15,884/s**) |
| 6106 `AtlasBossAcceleratingProjectiles` | `shaper_projectile` ("Shaper's Despair") | `ShaperProjectile` | 1400 ms | the three orbs of `Metadata/Projectiles/ShaperProjectile` (row 220: speed 5, collision radius 4); cold **5,639 – 8,459** a hit, always pierce, 25 % cold penetration, 5 % spell crit |
| 6089 `AtlasBossRetreat` | `shaper_banish_zana` | `ShaperBanishZana` | 2000 ms | empty stat set: the blink away, no damage |
| 6091 `AtlasBossFlickerSlam` | `shaper_teleport_slam` ("Shaper's Devastation") | `ShaperTeleportSlam` | 2000 ms | `is_area_damage`, +200 % final skill damage, −50 % final attack speed; the hit is the monster's default hit |
| 6111 `AtlasBulletHell` | `shaper_bullet_hell` | `ShaperBulletHell` | 5000 ms | the nova uses `ShaperBulletHellProjectile` (row 223: 375 units/s, radius 3); the normal stat set yields a final virtual count of 12 and cold damage 5,639–8,459 per projectile, with 25% cold penetration |
| 6090 `AtlasBossPortalWarp` | `shaper_open_portal` | `ShaperOpenPortal` | 2000 ms | `base_skill_effect_duration` **25 000 ms** (the portal stands for 25 s) |
| 6092 `AtlasBossTeleportPlayer` | `shaper_banish_player` | `ShaperBanishPlayer` | 1000 ms | empty stat set: the mechanic has no numbers in the tables |
| 3429 `ShaperSummonFragment` | `summon_specific_monsters_on_self` | `SummonSpecificMonsters` | 1000 ms | summon count 1 (2 at PlayerLevelReq 85), radius +120 %, `summoned_monsters_are_minions`, `monster_no_drops_or_experience`; SSM Id 194 (`_row` 181) has no `MonsterVarietiesKey` (`GameObjectRegisterKey` 40, `SummonEffect` 1085 = `ShaperBulletHellTeleport`, spawning the effect object rather than a monster) |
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
| CastFast | `bullethell` (the available CastFast clip; not entered by the normal `projectiles_nova` branch) | | Submerge | `teleportslam_disappear` (+ `teleport_disappear.ao`) |
| LongOpen | `portal_open` (the portal warp) | | ChangeToStance2 | `removehood` |
| Dance | `portal_hold` | | Teleport | `teleport` |
| Run / Idle / TakeHit / Block / Death | `run` / `idle` / `flinch` / `flinch` / `death` | | | |

The `.act` pool has a `stance NoHood` block with 20 mappings, and the 61-clip rig has 21 hooded/NoHood pairs. **Nineteen clips have no twin**, including the death and dialogue clips; `Death` maps to the same `death` clip in both stances. `TheShaper.ot` plays `removehood` at the half-health dialogue state, but contains no explicit stance-switch command, so the exact runtime stance transition is not established by that `.ot` alone. The rig (`Art/Models/Monsters/TheShaper/TheShaperBody/rig.amd`) gives the natural clip lengths and contact keyframes:

| clip | length | contact | | clip | length | contact |
|---|---|---|---|---|---|---|
| attack1 / attack3 | 1500 | 466 | | **beam_start** | **2500** | **2500** (the beam lands at the clip's last frame) |
| attack2 | 1500 | 533 | | bullethell (CastFast clip, not normal branch) | 366 | 332 |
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
(`TheShaperStandalone`) merges to fourteen components — **no `Transitionable`, no life bar** — and the Uber type
(`TheShaperUber`) has one state. The Shaper's own `.ot` adds:

- `Transitionable { num_states = 13 }` — 1 pre-battle, 2 talking, 3 fighting/banishing, 4 waiting, 5/6/7 talking
  (half health), 8/9 fighting/waiting, 10/11/12 talking (quarter health), 13 fighting;
- `on_transition_to_5`: `ShaperHalfHealthA` + `PlayAnimationByName(removehood)` — **half health drops the hood** (the
  animation only changes the actor's look, so every clip after it is a `_nohood` one and the server has to switch the actor's stance itself — the object type has no stance command); `on_transition_to_7`: `ShaperHalfHealthB` +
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


The local fight plays the client table's whole solo kit: Melee (481), Beam (6093), the accelerating projectiles (6106), Flicker Slam (6091), Retreat (6089), Banish Player (6092), Portal Warp (6090) and Bullet Hell (6111), plus the fragment summon (3429) and the level-85 Uber bullet-hell rows 6112–6114 (selected per completed phase in `ShaperFight.cs:593-594`). It does not drive `TheShaper.ot`'s `Transitionable` states yet (protocol `0x2bc`), the half-health `NoHood` stance or the death performance entities: `Agents/status/monsters.md` records that gap. What the client tables still do not fix is recorded per item below — the thresholds are Wiki/`.ot` structure, not table values.

**Summon target correction.** `alternate_minion` is resolved through `SummonedSpecificMonsters.Id` (confirmed by `SkillCatalog.LoadSummonedMonsters` and cross-checked against multiple known summons), not by `_row`. For `ShaperSummonFragment` (3429), value 194 resolves to SSM `_row 181`, whose `MonsterVarietiesKey` is NULL, `GameObjectRegisterKey` is 40, and `SummonEffect` is 1085 (`ShaperBulletHellTeleport`). For standalone effect 3571, value 541 resolves to SSM `_row 524` and `AnomalyStandalone` variety 5254. For Gauntlet effect 3684, value 688 resolves to SSM `_row 671`, likewise with `MonsterVarietiesKey` NULL, `GameObjectRegisterKey` 40, and `SummonEffect` 1085. As detailed below, `GameObjectRegisterKey = 40` spawns the bullet-hell/teleport effect object (`release_projectile.ao`), not a monster variety. [read-in-build: `GrantedEffectStatSets` rows 3438/3580/3693; `SummonedSpecificMonsters` rows 181/524/671; read from code: `SkillCatalog.LoadSummonedMonsters`]

- **Beam hit geometry**: the decompiled `ShaperBeam` fixes its aim cell when the cast starts and does not follow the player (`FUN_141a25890`), and neither the skill's stat set nor the `Projectiles` table holds a beam width or a maximum range. The old "60 cells long, 12 cells to either side" came from a historical observation with no reproducible runtime record, so it cannot be written as a client table value. The server's `InsideBeam` tests a 7-cell capsule (`ShaperFight.cs:276-285`; 7 cells is a development value, not a client table field) with no 30-cell cast-range limit. The original hitbox size stays `not-established`.
- **the accelerating projectiles**: three orbs, one per contact of the rig's `spellcast2` (433, 966 and 1533 ms of its
  2133 ms), each from the hand that throws it (the contacts' own positions in the rig). The client's tables hold only a
  pool's first contact, so the other two come from the rig. The local Gateway binds effect 6106 to `Projectiles` row 220
  (`ShaperProjectile`) and fires one piercing orb per `spellcast2` contact, so the three shots are spaced by the rig
  rather than by a server timer.
- **Flicker Slam / Shaper's Devastation**: the client action pool provides `teleportslam_disappear` (1000 ms, contact@566) and `teleportslam_appear` (1500 ms, contact@800), with `.ao` vanish, appear and ground-slam effects. Stat set 6099 has `is_area_damage`, `active_skill_damage_+%_final=200` and `active_skill_attack_speed_+%_final=-50`, so the 84-tier table describes three times the default hit before other scaling; at level 85 the same stat reads 400, i.e. ×5. Static reverse of `ShaperTeleportSlam` shows a contact-event latch (`0x9b8d`, the hash of `contact`) and a square query gated by a stat-pair matrix; its absolute extent depends on runtime values and remains `not-established`. The local Gateway reads stat set 6099's `active_skill_damage_+%_final` for effect 6091 instead of hard-coding a multiplier (`ShaperFight.cs:374-375`), currently triggers Flicker Slam when `distance is > 14 and < 70` (`ShaperFight.cs:327`), and uses a base impact radius of 9 cells scaled by `active_skill_area_of_effect_radius_+%_final` (`ShaperFight.cs:376`) — a development value, not the native extent. Earlier live observations of a visible ring remain useful for describing the art, but they do not prove the native hitbox or its exact radius.
- **Bullet Hell**: ordinary effect 6111 carries `projectiles_nova`, 11 additional projectiles (12 total) and cold damage 5,639–8,459 per projectile. The body rig has `bullethell_start` 3000 ms with `contact@2866`; the action's requested duration stretches that clip, so release is `D × 2866/3000` (about 4,776.7 ms when `D=5000 ms`). Static reverse of `ShaperBulletHell` shows the normal branch entering the nova helper: it computes `angle = i × 2π/M + offset` and creates all `M` projectiles synchronously. The normal stat set has `projectiles_nova` but no `projectiles_barrage`, so the 366 ms `CastFast` repeat path is not the ordinary Shaper path. The server fires twelve rings about 0.9 s apart, each a short 1.6 s action whose twelve shots form a full circle (`ShaperFight.cs:582-599`), and he blinks to a new cell before each of them. The exact rendered count and the ring's orientation still need runtime confirmation.
- **Portal Warp (6090)**: `CastTime` 2000 ms with `base_skill_effect_duration` 25,000 ms; `.act` maps `LongOpen` to `portal_open` (1500 ms, contact@833) and `Dance` to `portal_hold` (533 ms loop). The local Gateway has effect 6090 in the Shaper's skill table and in the fight rotation, held for its 25 s duration. Its monster pool is the `inferred-from-caller` candidate set, not a table edge: `MonsterVarieties` 5295–5309 are fifteen `Shaped*` minions that split into five thematic groups of three matching the five portal spawners. The collector's five preloaded `MiscObjects` rows (106–110) prove the client loads five generator resources; they do not establish a five-summon count or a roster.

Open, with what the data adds for each:

1. **The threshold structure matches; the per-state sync is not implemented yet.** `AtlasBosses.Phases()` gives the Shaper `[50, 25]` below level 85 (`AtlasBosses.cs:449-458`: the Incarnation of Fear has no gate, the Uber Dread `[90, 60, 30]`, Hunger and the Black Star `[66, 33]`, the Maven and the fragments `[50]`, every other boss `[75, 50, 25]`), and the fight's intermission takes the two thresholds that read as `NextPercent: 50 or 25` (`ShaperFight.cs:545`). The server does **not** drive the `.ot` `Transitionable` states (protocol `0x2bc`), the half-health `NoHood` stance or the death performance entities. The client presents two half- and quarter-health dialogues and two `Fighting / Banishing → Waiting` cycles, and poewiki describes the two banishments at 50% and 25%; neither source supports a 75% portal threshold, so `[50, 25]` is a conclusion from the structure and the wiki, not a table value.
2. **The player banish (6092)**: `.act` uses the `banish` clip and the client action class computes neither an area nor a destination. The wiki describes the two passageway trips and their end bosses as The Uncreated / The Unshaped. The server picks the destination itself and opens the way back when the memory's boss falls; the action class never does.
3. **The portal warp (6090)**: `.act` maps `LongOpen` to `portal_open` (1500 ms, contact@833) and `Dance` to `portal_hold` (533 ms loop). The collector preloads five `MiscObjects` spawners (`TheShaperMonsterSpawner1..5`); their `ZonePortal2` assets are separate objects. The server casts 6090 for its 25 s hold and summons `Shaped*` minions from it; the spawner resources and the monster roster remain as described above and below.
4. **Uber data rows (6112-6115, 6802)**: 6112-6114 are the level-85 Bullet Hell phases for the solo Uber Shaper (they carry only the 85 row), while 6115 and 6802 belong to the Shaper in Uber Elder. `MonsterVarieties 5281` does not carry retreat 6089 or player banish 6092. On `main`, `UberElderShaperEffects` (`AtlasBosses.cs:478-479`, selected at `:571`) drops 6089, 6092 and 3429 but does not yet substitute 6802 or 6115, and `ShaperFight` currently uses `ShaperImmunityRow` (`1028`) and emits `ShaperShieldOffArt` (`AtlasBossFight.cs:271`) for both forms instead of skipping `immune_shield_off.ao` on 5281 (whose `TheShaperUber.ot` already plays it on buff loss) and using `764` on solo 5276.

Implementation differences to keep visible when extending the fight:

- The body `bullethell_start` clip is 3000 ms with contact@2866. The native Shaper action scales it to the requested duration, then synchronously creates one `projectiles_nova` ring; the ordinary stat set's 11 additional projectiles produce a final virtual count of 12. The local collision flights use the accepted action duration × `2866/3000` and have no sequential delay. Uber rows 6112–6115 have their own additional-projectile counts and are calculated separately. No exact rendered count or world-facing rotation has been proven in a live client yet.
- `AtlasBosses.SkillsFor` sends effect stats along with a swing, so the client's skill record can supply duration data. The local fight does not yet drive the `.ot` `Transitionable` state machine through states 1..13.
- The client Beam action pins the aim cell and the stat set supplies a 3 s effect duration. The local Gateway starts the exposure immediately and tests a 7-cell capsule; the 7 cells are a development value, and the native width has no static field (`not-established`).
- The client Slam stat is +200% final skill damage at level 84 (+400% at 85), which the Gateway reads from stat set 6099 rather than hard-coding. Its 9-cell circle is likewise a development value; the native absolute radius has no static field (`not-established`).
- The `uber_shaper_immune_buff` off-art callback is in `TheShaperUber.ot` (for `MonsterVarieties 5281`). When updating the Uber Elder Shaper shield, avoid emitting `immune_shield_off.ao` from the server for 5281 so it does not play twice.
- `3429` and `3684` both resolve through `SummonedSpecificMonsters` to `GameObjectRegisterKey = 40`, which spawns a bullet-hell release / teleport effect object (`SummonEffect` 1085, `release_projectile.ao`), not a monster. No variety can be found there because none is meant to be.
- **A chosen cell has to be asked for, not snapped to.** `AreaLayout.Near` searches a radius-6 square even when the cell it is given is walkable, so a cell chosen for a geometry ("the gate stands between him and the player", "the blink lands within N cells of the player") can move up to six cells off and break the geometry it was picked for. Take the exact cell when it is walkable, accept a snapped cell only when it is within three cells of the request, and check the geometry against the cell that was actually chosen. Measured live: with the snapping unguarded the gate sat about eight cells sideways of the player's line to the Shaper and only eight and a half cells from him; with the guards it sits on the line, between them, twelve cells apart.

## Static reverse engineering updates (3.29.3c / build 327984)

- **The white Anomaly**: the Shaper's encounter summons variety `Metadata/Monsters/Anomaly/Anomaly` (5253), whose two effects are row 5824 `AnomalyFrostboltNovaSpace` (stat set 5831) and row 2684 `AnomalySuicideExplosion` (stat set 2694). Stat set 5831 carries `active_skill_base_area_of_effect_radius` **20** and `active_skill_base_secondary_area_of_effect_radius` **20** with `active_skill_area_of_effect_radius_+%_final` **-36** (20 x 0.64 = 12.8 cells after the area rule), `cast_on_death_pct` **100**, `ground_maelstrom_art_variation` **3**, `chilled_ground_base_magnitude_override` **30**, the implicit flags `is_area_damage`, `spell_damage_modifiers_apply_to_skill_dot` and `infinite_skill_effect_duration`, and the cold numbers `spell_minimum_base_cold_damage` **4033** / `spell_maximum_base_cold_damage` **5377** / `base_cold_damage_to_deal_per_minute` **756152**. Those values come from `BaseResolvedValues`, not from `FloatStatsValues`: the loader pairs each `FloatStats` id with the matching `BaseResolvedValues` entry (`SkillCatalog.cs`, `Pairs(Ints(r, "FloatStats"), Ints(r, "BaseResolvedValues"))`), so the 1.2 / 1.6 / 13.5 in `FloatStatsValues` are coefficients and not the damage. Stat set 2694 carries only the implicit `is_area_damage`. So the explosion's reach and its cold numbers are table values, the vortex ground lasts until the encounter ends, and the ground's 756152 per minute is the ground rate rather than a hit. Measured live at level 84: the explosion lands a cold 4033–5377 (1216 after the character's cold resistance) inside the 12.8-cell radius the area rule gives, and the cold ground object is created and covers the player. [read-in-build: `GrantedEffects` rows 5824/2684, `GrantedEffectStatSets` rows 5831/2694, `GrantedEffectStatSetsPerLevel` rows 44684/25722 (stat sets 5831/2694)]
- The ordinary `AtlasBulletHell` path is the nova branch, not the barrage branch. `FUN_1419f1960` obtains the requested action duration through the `virtual_base_spell_cast_time_ms` stat (id `0x24b9`) and the speed-adjusted `+0x788` vtable call; `FUN_141ea0280` scales the natural `bullethell_start` clip to that duration, so contact is `D × 2866/3000`. `FUN_141ba5600` gates the `+0x498` CastFast/repeat path on `projectiles_barrage` (`0x29ce`), which the normal 6111/SS6119 stat set does not have. The contact chain reaches `+0x4b8` (`FUN_1419f59c0`) and then the nova helper; `FUN_141bbbf90` computes `i × 2π/M + offset` and synchronously calls the per-projectile launch for each `i < M`. Normal +11 additional projectiles therefore yields final virtual count 12. Uber rows 6112–6115 carry their own counts (6/7/8/7 without extra modifiers) and must not inherit 12. The earlier decimal-992/83-ms interpretation was an offset/float-field mistake (`+0x3e0`), not a timer; no server sequential delay is supported. The nova is **centred on the caster**: the projectile factory calls the nova helper with a final offset of 0.0 and the ring's base direction comes from the caster's own facing at the contact, not from a target cell — so the action is cast in place and the ring leaves from where he stands, twelve shots roughly 30° apart. **The client only moves a monster between actions**: measured live, a 0x1d4 teleport sent while the 5 s `BarrageStart` action runs is ignored and the visible nova stops appearing, and the action's aim cell does not move him at all (a 19-cell aim left him in place). The retail fight has him in a different cell for each barrage, so the server blinks him first (0x1d4, with the teleport art) and casts from there; the distance is a development value. [read-in-build / read-in-disassembler: `GrantedEffects` 6111–6115 (`GrantedEffectStatSets` 6119–6123); `FUN_1419f1960`, `FUN_141ea0280`, `FUN_141ba5600`, `FUN_141ba7130`, `FUN_141bbbf90`, `FUN_141bb3e30`, `FUN_141bb4f10`, `FUN_141bac460`, and the contact callback chain]
- `ShaperOpenPortal` collector preloads five `MiscObjects` rows, 106–110 (`TheShaperMonsterSpawner1..5`). Their object types use the active `ZonePortal2` Kaom/Pit/CityStalker/Spider/Bandit portal assets. This proves five generator resources are loaded; it does **not** by itself establish a five-summon count or a monster roster. The client action has a 25 s lifetime timer, which the local Gateway now honours.
- The client does load `Data/SummonedSpecificMonsters.dat`: `FUN_141c69860` requests that path. The `client_data_reader` index having zero rows for it is a vocabulary coverage gap, not evidence that the table is unread.
- Consequences for effects 3429 and 3684: both resolve to rows with `GameObjectRegisterKey=40`, `MonsterVarietiesKey=NULL` and `SummonEffect=1085` (`ShaperBulletHellTeleport`, `bullet_hell/release_projectile/release_projectile.ao`). Under the definition above they generate the Shaper's bullet-hell release/teleport effect object, **not a monster** — which is why no variety could ever be found there. Key 146 (`ShaperTeleportArrive`, `instant_teleport.ao`) belongs to the same Shaper effect family and corroborates the reading. The portal's actual monsters are therefore not specified by these two rows; `TheShaperPortal1..5` (`MiscObjects` 106–110, `server_only`) are generator/art resources only.
- The banish action classes do not select an area or destination cell. `ShaperBanishZana` constructor loads `Metadata/NPC/Shaper` and `NPCTextAudio` id `ShaperBanishRandom` (row 1369); destination selection belongs to server-side area transfer logic.
- Buff row 764 `shaper_immune` maps through `BuffVisuals` row 649 to `TheShaper/immune_buff/immune_buff2.epk`; row 1028 `uber_shaper_immune_buff` maps through visual row 823 to the Elder portal-action `shaper_shield.epk`. `TheShaperUber.ot` has the explicit `on_lose_uber_shaper_immune_buff` shield-off callback; `TheShaper.ot` has no matching Buffs hook, so the solo shield's exact visual binding remains not established.
- `ShaperBanishZana` collector requests buff id `shaper_immune_large`, but that id is absent from this build's `BuffDefinitions`. This is a stale/missing lookup and must not be used as evidence for a live buff.
- `SummonShaperApparition` (GrantedEffects 12580 / ActiveSkills 1879, `Summon Shaper Memory`) is not in `TheShaperBoss` variety 5276's GrantedEffectsKeys. Its description says it consumes Remembrance and summons a Shaper memory that uses one skill. The action class locates `WhisperingNebulaHeld.ao`; it creates/attaches `Metadata/MiscellaneousObjects/TheShaperApparition`, an invulnerable one-life object with `DiesAfterTime`. This is an item-style apparition skill; mapping it to the Wiki's Phase 3 / Uber Shaper clones is not established.

## How this was read

- the client archive: the Shaper's metadata, effect packs and animation pools, and
  `Art/Models/Monsters/TheShaper/TheShaperBody/rig.amd` for the clip lengths and contact keyframes; the
  archive's own path index holds 1,245,702 paths, and the Shaper's assets are the ones under
  `^metadata/(monsters/atlasbosses/theshaper|effects/spells/monsters_effects/atlasofworldsbosses/theshaper)` and
  `^art/models/monsters/theshaper/`;
- the extracted client tables: `GrantedEffects`, `GrantedEffectStatSets(PerLevel)`, `Stats`, `Mods`,
  `BuffDefinitions`, `Projectiles`, `MonsterTypes`, `DefaultMonsterStats`, `MonsterMapBossDifficulty`,
  `MonsterMapDifficulty`, `WorldAreas`, `MonsterVarieties`, `SummonedSpecificMonsters`, `object_types`;
- the code: `Modules/Core/Game/Monster/ShaperFight.cs`, `AtlasBossFight.cs`, `AtlasBosses.cs`,
  `src/GameServer.Gateway/World/MapBossFights.cs`; live checks launch the client through `scripts/dev/live.ps1`.
