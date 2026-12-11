# The Maven (`TheCollector`) — animation tables and VFX assets

Client: Path of Exile 3.29.3c, read from the game's GGPK index with `scripts/re/ggdump` (read-only). Everything in the tables below is **read-in-build** unless a line says *inferred*; *inferred* rows are interpretation (which game mechanic a clip belongs to), never invented clip names — every clip string is copied verbatim from the file.

Raw extracted files: `F:/LocalExile-RE-Database/Tools/re/out/maven_ggpk/` (`monsters/` = flat single-file extracts, `effects/` = the full Maven effect tree with directories). Every row's source file is listed in `data/animations.json` under `extracted_files`.

## 1. What exists in the client

| Family (regex) | Paths found | Extracted |
|---|---|---|
| `^metadata/monsters/thecollector/` | 28 | 16 `.ot`, 6 `.act`, 6 `.ao` |
| `^metadata/monsters/mavenboss/` | 4 | 3 `.ot`, 1 `.act` |
| `^metadata/monsters/shapercthulhuboss/` | 13 | 4 `.ao` (`TheCollectorBrain` + 3 attachments) |
| `^metadata/monsters/invisiblefire/` (maven only) | 7 | 7 `.ot` |
| `^metadata/effects/.../atlasofworldsbosses/maven/` | 500 | 231 `.pet`, 74 `.ao`, 56 `.mat` |

Index total 1,245,702 paths. The Maven effect tree holds 361 particle/shader files (231 `.pet`, 74 `.ao`, 56 `.mat`); the other 140 paths are `.epk`/`.fxgraph`/`.trl`, left unextracted because they are not particle/shader definitions asked for here.

## 2. Animation tables (`.act`)

`.act` maps a **skill/action name** to the **animation clip** the model plays. `then "clip"` chains a second clip; `@Name` means "the clip of that other animation"; `effect "…" "mode"` starts a rigged effect (`.ao`) and plays its animation `mode`. Stance animations are written `stanceN/Anim` in the JSON (the file nests them under `stance stanceN { }`).

### `metadata/monsters/thecollector/thecollector.act`

animated_object: `Metadata/Monsters/TheCollector/TheCollector.ao`

| Animation | Clip sequence | Effect started |
|---|---|---|
| `Idle` | `idle_01` | — |
| `Taunt` | `@Idle` | — |
| `Melee` | `attack_01` | — |
| `TakeHit` | `flinch_small_01` | — |
| `Run` | `run_01` | — |
| `Death` | `death_fizzle_01` | — |
| `Emerge` | `start_fight_01` | `rig.ao` (animate) |
| `Teleport` | `landed_teleport_01` | — |
| `HeavyStrike` | `teleport_01` | — |
| `SpellProjectile` | `spellcast_projectile_01` then `spellcast_projectile_02` | `rig.ao` (animate) |
| `SpellAreaOfEffectFire` | `summon_orbs_01` | — |
| `SpellAreaOfEffectLightning` | `cannon_01` | `rig.ao` (animate) |
| `SpellAreaOfEffectChaos` | `spellcast_aoe_01` | — |
| `SpellAreaOfEffectCold` | `carpet_bomb_01` | — |
| `SpellProjectileFire` | `cannon_super_01` | `onact_cannon_super.ao` (animate) |
| `ChangeToStance4` | `memory_start_01` | — |
| `ChangeToStance1` | `start_fight_01` | — |
| `HookOut` | `memory_start_01` | — |
| `Cyclone` | `memory_channel_chill_01` | — |
| `BlastRain` | `memory_chill_to_angry_01` | — |
| `LongOpen` | `memory_channel_angry_01` | — |
| `HookIn` | `memory_finish_01` | — |
| `GroundSlam` | `detonate_01` | — |
| `stance2/Idle` | `idle_relaxed_01` | — |
| `stance3/Idle` | `landed_idle_01` | — |
| `stance3/HeavyStrike` | `landed_teleport_01` | — |

### `metadata/monsters/mavenboss/mavenbrainboss.act`

animated_object: `Metadata/Monsters/ShaperCthulhuBoss/TheCollectorBrain.ao`

| Animation | Clip sequence | Effect started |
|---|---|---|
| `Idle` | `idle_01` | — |
| `Death` | `landed_death_01` | — |
| `Taunt` | `@Idle` | — |
| `Melee` | `epic_projectile_01` | `rig.ao` (animate) |
| `TakeHit` | `flinch_bwd_01` | — |
| `TakeHitForward` | `flinch_fwd_01` | — |
| `TakeHitBackward` | `flinch_bwd_01` | — |
| `TakeHitLeft` | `flinch_left_01` | — |
| `TakeHitRight` | `flinch_right_01` | — |
| `Run` | `run_01` | — |
| `Emerge` | `intro_01` | `rig.ao` (animate) |
| `HookOut` | `land_01` | — |
| `Cyclone` | `landed_idle_01` | — |
| `HookIn` | `take_off_01` | — |
| `ShadowProjectiles` | `landed_idle_01_01` | — |
| `SpellAreaOfEffect` | `ion_cannon_01` | — |
| `SpellProjectile` | `epic_barrage_01` | — |
| `SpellProjectileFire` | `epic_beam_01` | — |
| `SpellProjectileCold` | `epic_projectile_01` | `rig.ao` (animate) |
| `ChangeToStance2` | `land_dying_01` | `rig.ao` (land_dying_01) |
| `stance2/Idle` | `landed_dying_idle_01` | — |

### `metadata/monsters/thecollector/thecollectormap.act`

animated_object: `Metadata/Monsters/TheCollector/TheCollector.ao`

| Animation | Clip sequence | Effect started |
|---|---|---|
| `Idle` | `idle_01` | — |
| `Taunt` | `@Idle` | — |
| `Melee` | `@Idle` | — |
| `Run` | `@Idle` | — |
| `Death` | `flying_exit_01` | — |
| `SpellBuff` | `flying_spellcast_projectile_01` | — |
| `SpellBuffFast` | `flying_spellcast_projectile_01` | — |
| `SpellAreaOfEffect` | `flying_spellcast_projectile_01` | — |
| `SpellAreaOfEffectLightning` | `flying_spellcast_aoe_01` | — |
| `Revive` | `flying_spellcast_projectile_01` | — |
| `SpellBuffFire` | `buff_orbs` | — |
| `SpellBuffCold` | `debuff_orbs` | — |
| `SpellBuffLightning` | `volatile_orbs` | — |
| `SpellBuffChaos` | `charge_orbs` | — |
| `SpellProjectileChaos` | `space_vines` | — |
| `SpellAreaOfEffectChaos` | `summon_keystone_bosses` | — |
| `ChangeToStance2` | `fly_up_01` | — |
| `stance2/Idle` | `flying_idle_01` | — |
| `stance2/Taunt` | `@Idle` | — |
| `stance2/Melee` | `@Idle` | — |
| `stance2/Run` | `@Idle` | — |

### `metadata/monsters/thecollector/thecollectormapsupporter.act`

animated_object: `Metadata/Monsters/TheCollector/TheCollectorSupporter.ao`

| Animation | Clip sequence | Effect started |
|---|---|---|
| `Idle` | `idle_01` | — |
| `Taunt` | `@Idle` | — |
| `Melee` | `@Idle` | — |
| `Run` | `@Idle` | — |
| `Death` | `flying_exit_01` | — |
| `SpellBuff` | `spellcast_projectile_01` | — |
| `SpellBuffFast` | `spellcast_projectile_01` | — |
| `SpellAreaOfEffect` | `spellcast_projectile_01` | — |
| `SpellAreaOfEffectLightning` | `spellcast_projectile_02` | — |
| `Revive` | `spellcast_projectile_01` | — |
| `SpellBuffFire` | `buff_orbs` | — |
| `SpellBuffCold` | `debuff_orbs` | — |
| `SpellBuffLightning` | `volatile_orbs` | — |
| `SpellBuffChaos` | `charge_orbs` | — |
| `SpellProjectileChaos` | `space_vines` | — |
| `SpellAreaOfEffectChaos` | `summon_keystone_bosses` | — |
| `ChangeToStance2` | `fly_up_01` | — |
| `stance2/Idle` | `idle_01` | — |
| `stance2/Taunt` | `@Idle` | — |
| `stance2/Melee` | `@Idle` | — |
| `stance2/Run` | `run_01` | — |

### `metadata/monsters/thecollector/thecollectorbrainorbitdaemon.act`

animated_object: `Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/Maven/brain/projectiles/sml_projectile.ao`

| Animation | Clip sequence | Effect started |
|---|---|---|
| `Idle` | `idle` | — |
| `Run` | `@Idle` | — |
| `Death` | `death` | — |
| `Taunt` | `@Idle` | — |
| `SpellAreaOfEffect` | `spellcast` | — |
| `stance2/Idle` | `enraged_idle` | — |
| `stance2/SpellAreaOfEffect` | `enraged_spellcast` | — |

### `metadata/monsters/thecollector/thecollectormaporb.act`

animated_object: `Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/Maven/buffs/buffing_orbs/buff_orbs.ao`

| Animation | Clip sequence | Effect started |
|---|---|---|
| `Idle` | `idle` | — |
| `TakeHit` | `emerge` | — |
| `Run` | `move` | — |
| `Death` | `death` | — |
| `Taunt` | `@Idle` | — |
| `Emerge` | `emerge` | — |
| `SpellAreaOfEffect` | `spellcast_01` | — |
| `SpellProjectile` | `dissolve` | — |
| `SpellBuffFire` | `@SpellAreaOfEffect` | — |

### `metadata/monsters/thecollector/mavenbrainvoidsanddaemon.act`

animated_object: `Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/Maven/brain/decelerating_projectile/rig.ao`

| Animation | Clip sequence | Effect started |
|---|---|---|
| `Idle` | `proj_ground` | — |
| `Run` | `@Idle` | — |
| `Death` | `impact` | — |
| `Taunt` | `@Idle` | — |
| `SpellAreaOfEffect` | `chargeup` | — |

## 3. Which animation does skill X play

The skill→action-name link is the server's job (it sends the action), so the left column is the action name from the client and the right column is *inferred* game meaning.

### 3.1 The Maven herself — `TheCollector.act`

| Action (client) | Clips | Inferred game use |
|---|---|---|
| `Idle` | `idle_01` | idle loop *(inferred)* |
| `Taunt` | `@Idle` | alias of Idle (`@Idle`) *(inferred)* |
| `Melee` | `attack_01` | close-range attack *(inferred)* |
| `TakeHit` | `flinch_small_01` | flinch when hit *(inferred)* |
| `Run` | `run_01` | walk / reposition *(inferred)* |
| `Death` | `death_fizzle_01` | death (fizzle out) *(inferred)* |
| `Emerge` | `start_fight_01` | fight start — plays `start_fight_01` + `start_fight_01/rig.ao` *(inferred)* |
| `Teleport` | `landed_teleport_01` | arrive after a teleport *(inferred)* |
| `HeavyStrike` | `teleport_01` | teleport out (wind-up) *(inferred)* |
| `SpellProjectile` | `spellcast_projectile_01` then `spellcast_projectile_02` | projectile attack — 2-clip combo, second half drives `spellcast_projectile_02/rig.ao` *(inferred)* |
| `SpellAreaOfEffectFire` | `summon_orbs_01` | fire AoE (summon orbs) *(inferred)* |
| `SpellAreaOfEffectLightning` | `cannon_01` | lightning cannon AoE + `cannon_01/rig.ao` *(inferred)* |
| `SpellAreaOfEffectChaos` | `spellcast_aoe_01` | chaos AoE *(inferred)* |
| `SpellAreaOfEffectCold` | `carpet_bomb_01` | cold carpet bomb AoE *(inferred)* |
| `SpellProjectileFire` | `cannon_super_01` | big fire projectile (`cannon_super_01`) + `onact_cannon_super.ao` *(inferred)* |
| `ChangeToStance4` | `memory_start_01` | switch to the memory-game stance *(inferred)* |
| `ChangeToStance1` | `start_fight_01` | switch back to default (also the emerge stance) *(inferred)* |
| `HookOut` | `memory_start_01` | memory-game hook out *(inferred)* |
| `Cyclone` | `memory_channel_chill_01` | channelled memory attack (chill) *(inferred)* |
| `BlastRain` | `memory_chill_to_angry_01` | memory chill→angry transition *(inferred)* |
| `LongOpen` | `memory_channel_angry_01` | channelled angry memory attack *(inferred)* |
| `HookIn` | `memory_finish_01` | memory-game finish *(inferred)* |
| `GroundSlam` | `detonate_01` | ground slam / detonate *(inferred)* |
| `stance2/Idle` | `idle_relaxed_01` | relaxed idle (stance 2) *(inferred)* |
| `stance3/Idle` | `landed_idle_01` | landed idle (stance 3) *(inferred)* |
| `stance3/HeavyStrike` | `landed_teleport_01` | landed teleport *(inferred)* |

### 3.2 The Maven's brain — `MavenBrainBoss.act`

| Action (client) | Clips | Inferred game use |
|---|---|---|
| `Idle` | `idle_01` | idle loop *(inferred)* |
| `Death` | `landed_death_01` | death (`landed_death_01`) *(inferred)* |
| `Taunt` | `@Idle` | alias of Idle *(inferred)* |
| `Melee` | `epic_projectile_01` | epic projectile (also drives `epic_proj_01/rig.ao`) *(inferred)* |
| `TakeHit` | `flinch_bwd_01` | flinch *(inferred)* |
| `TakeHitForward` | `flinch_fwd_01` | flinch from the front *(inferred)* |
| `TakeHitBackward` | `flinch_bwd_01` | flinch from behind *(inferred)* |
| `TakeHitLeft` | `flinch_left_01` | flinch from the left *(inferred)* |
| `TakeHitRight` | `flinch_right_01` | flinch from the right *(inferred)* |
| `Run` | `run_01` | move *(inferred)* |
| `Emerge` | `intro_01` | intro + `brain/on_act/intro/ao/rig.ao` *(inferred)* |
| `HookOut` | `land_01` | land *(inferred)* |
| `Cyclone` | `landed_idle_01` | hover idle *(inferred)* |
| `HookIn` | `take_off_01` | take off *(inferred)* |
| `ShadowProjectiles` | `landed_idle_01_01` | shadow-projectile barrage pose *(inferred)* |
| `SpellAreaOfEffect` | `ion_cannon_01` | ion cannon AoE *(inferred)* |
| `SpellProjectile` | `epic_barrage_01` | epic barrage *(inferred)* |
| `SpellProjectileFire` | `epic_beam_01` | epic beam *(inferred)* |
| `SpellProjectileCold` | `epic_projectile_01` | epic projectile + rig *(inferred)* |
| `ChangeToStance2` | `land_dying_01` | death-approach stance (`land_dying_01`) + rig *(inferred)* |
| `stance2/Idle` | `landed_dying_idle_01` | dying idle (stance 2) *(inferred)* |

### 3.3 The map / memory variants

`TheCollectorMap.act` (map boss fights) and `TheCollectorMapSupporter.act` (the hologram supporter) reuse `TheCollector.ao`. Both have **no `SpellProjectile`** at all; instead every casting action is mapped onto the *flying* clips, and the four elemental orbs are separate buff animations:

| Action | Map boss | Supporter |
|---|---|---|
| `Idle` | `idle_01` | `idle_01` |
| `Taunt` | `@Idle` | `@Idle` |
| `Melee` | `@Idle` | `@Idle` |
| `Run` | `@Idle` | `@Idle` |
| `Death` | `flying_exit_01` | `flying_exit_01` |
| `SpellBuff` | `flying_spellcast_projectile_01` | `spellcast_projectile_01` |
| `SpellBuffFast` | `flying_spellcast_projectile_01` | `spellcast_projectile_01` |
| `SpellAreaOfEffect` | `flying_spellcast_projectile_01` | `spellcast_projectile_01` |
| `SpellAreaOfEffectLightning` | `flying_spellcast_aoe_01` | `spellcast_projectile_02` |
| `Revive` | `flying_spellcast_projectile_01` | `spellcast_projectile_01` |
| `SpellBuffFire` | `buff_orbs` | `buff_orbs` |
| `SpellBuffCold` | `debuff_orbs` | `debuff_orbs` |
| `SpellBuffLightning` | `volatile_orbs` | `volatile_orbs` |
| `SpellBuffChaos` | `charge_orbs` | `charge_orbs` |
| `SpellProjectileChaos` | `space_vines` | `space_vines` |
| `SpellAreaOfEffectChaos` | `summon_keystone_bosses` | `summon_keystone_bosses` |
| `ChangeToStance2` | `fly_up_01` | `fly_up_01` |
| `stance2/Idle` | `flying_idle_01` | `idle_01` |
| `stance2/Taunt` | `@Idle` | `@Idle` |
| `stance2/Melee` | `@Idle` | `@Idle` |
| `stance2/Run` | `@Idle` | `run_01` |

Small actor tables (orbit daemons and orbs) — these are the objects the boss spawns, not bosses themselves:

- **`thecollectorbrainorbitdaemon.act`** — animated_object `Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/Maven/brain/projectiles/sml_projectile.ao`: `Idle`→idle; `Run`→@Idle; `Death`→death; `Taunt`→@Idle; `SpellAreaOfEffect`→spellcast; `stance2/Idle`→enraged_idle; `stance2/SpellAreaOfEffect`→enraged_spellcast
- **`thecollectormaporb.act`** — animated_object `Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/Maven/buffs/buffing_orbs/buff_orbs.ao`: `Idle`→idle; `TakeHit`→emerge; `Run`→move; `Death`→death; `Taunt`→@Idle; `Emerge`→emerge; `SpellAreaOfEffect`→spellcast_01; `SpellProjectile`→dissolve; `SpellBuffFire`→@SpellAreaOfEffect
- **`mavenbrainvoidsanddaemon.act`** — animated_object `Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/Maven/brain/decelerating_projectile/rig.ao`: `Idle`→proj_ground; `Run`→@Idle; `Death`→impact; `Taunt`→@Idle; `SpellAreaOfEffect`→chargeup

## 4. Monster definitions (`.ot`) — `extends` chains and state logic

`TheCollector.ot`, `TheCollectorEnraged.ot` and `TheCollectorEnragedGauntlet.ot` are three-line stubs that only `extends "Metadata/Monsters/TheCollector/TheCollectorBase"`. **All the behaviour lives in `TheCollectorBase.ot`** (abstract, `extends Monster` + `BossLifeBar`), so the normal, enraged and gauntlet Maven are behaviourally identical in the client.

| `.ot` | version | abstract | extends |
|---|---|---|---|
| `invisiblefire/maven/invisiblefiremovedaemonmaventarget1.ot` | 3 |  | `Metadata/Monsters/InvisibleFire/Maven/InvisibleFireMoveDaemonMavenTargetBase` |
| `invisiblefire/maven/invisiblefiremovedaemonmaventarget2.ot` | 3 |  | `Metadata/Monsters/InvisibleFire/Maven/InvisibleFireMoveDaemonMavenTargetBase` |
| `invisiblefire/maven/invisiblefiremovedaemonmaventarget3.ot` | 3 |  | `Metadata/Monsters/InvisibleFire/Maven/InvisibleFireMoveDaemonMavenTargetBase` |
| `invisiblefire/maven/invisiblefiremovedaemonmaventarget4.ot` | 3 |  | `Metadata/Monsters/InvisibleFire/Maven/InvisibleFireMoveDaemonMavenTargetBase` |
| `invisiblefire/maven/invisiblefiremovedaemonmaventarget5.ot` | 3 |  | `Metadata/Monsters/InvisibleFire/Maven/InvisibleFireMoveDaemonMavenTargetBase` |
| `invisiblefire/maven/invisiblefiremovedaemonmaventarget6.ot` | 3 |  | `Metadata/Monsters/InvisibleFire/Maven/InvisibleFireMoveDaemonMavenTargetBase` |
| `invisiblefire/maven/invisiblefiremovedaemonmaventargetbase.ot` | 3 |  | `Metadata/Monsters/InvisibleFire/InvisibleFire` |
| `mavenboss/mavenbrainboss.ot` | 3 |  | `Metadata/Monsters/Monster` |
| `mavenboss/mavenbrainbossgauntlet.ot` | 3 |  | `Metadata/Monsters/Monster` |
| `mavenboss/mavenkeystoneextrabossmarker.ot` | 3 |  | `nothing` |
| `thecollector/gauntlet/thecollectormapsupporter.ot` | 3 |  | `Metadata/Monsters/Monster` |
| `thecollector/mavenbrainvoidsanddaemon.ot` | 3 |  | `Metadata/Monsters/Monster` |
| `thecollector/mavenbrainvoidsanddaemonunholygauntlet.ot` | 3 |  | `Metadata/Monsters/Monster` |
| `thecollector/thecollector.ot` | 3 |  | `Metadata/Monsters/TheCollector/TheCollectorBase` |
| `thecollector/thecollectorbase.ot` | 3 | yes | `Metadata/Monsters/Monster`<br>`Metadata/Monsters/BossLifeBar` |
| `thecollector/thecollectorbrainorbitdaemon.ot` | 3 |  | `Metadata/Monsters/Monster` |
| `thecollector/thecollectorenraged.ot` | 3 |  | `Metadata/Monsters/TheCollector/TheCollectorBase` |
| `thecollector/thecollectorenragedgauntlet.ot` | 3 |  | `Metadata/Monsters/TheCollector/TheCollectorBase` |
| `thecollector/thecollectormap.ot` | 3 |  | `Metadata/Monsters/Monster` |
| `thecollector/thecollectormapbeamorb.ot` | 3 |  | `Metadata/Monsters/Monster` |
| `thecollector/thecollectormapbeamorbsmall.ot` | 3 |  | `Metadata/Monsters/Monster` |
| `thecollector/thecollectormapbufforb.ot` | 3 |  | `Metadata/Monsters/Monster` |
| `thecollector/thecollectormaporb.ot` | 3 |  | `Metadata/Monsters/Monster` |
| `thecollector/thecollectormapsupporter.ot` | 3 |  | `Metadata/Monsters/Monster` |
| `thecollector/thecollectormapvolatileorb.ot` | 3 |  | `Metadata/Monsters/Monster` |
| `thecollector/voidsand.ot` | 3 |  | `Metadata/Effects/Spells/ground_effects/VisibleServerGroundEffect` |

### 4.1 `TheCollectorBase.ot` — state surface (verbatim)

```
StateMachine
{
	define_shared_state =
	"
		zoom;
		pre_emerge_fx=1;
		recreating;
		robe;
	"
}
```

Actor basics (verbatim):

```
Actor
{
	slow_animations_go_to_idle = false
	basic_action = "Emerge"
	basic_action = "ChangeToStance1"
	basic_action = "ChangeToStance2"
	basic_action = "ChangeToStance3"
	basic_action = "ChangeToStance4"
	basic_action = "ChangeToStance1Immediate"
	basic_action = "ChangeToStance2Immediate"
	basic_action = "ChangeToStance3Immediate"
	basic_action = "ChangeToStance4Immediate"
}
```

Skill/event hooks that exist (read-in-build): `on_event_start_face_for_MonsterProjectileSpell`, `on_end_or_destroy_MonsterProjectileSpell`, `on_event_start_face_for_EmptyActionSpell2`, `on_end_or_destroy_EmptyActionSpell2` (all four just shorten the animated turn to 0.05 s while the skill runs and restore 0.5 s after), `on_effect_end_TeleportMavenToCentre`, `on_end_or_destroy_Teleport`, `on_end_or_destroy_MavenMemoryGame`, `on_event_teleport_out`/`_in`, `on_death`, `on_spawned_alive`.

### 4.2 `MavenBrainBoss.ot` — state surface (verbatim)

```
StateMachine
{
	define_shared_state =
	"
		emerged;
		life_threshold;
		bodyfx=1;
		pause_orbit;
		fast_turning;
		shield;
		despawn;
		envoy_shield;
		flappy_bird;
	"

	on_state_pause_orbit_1 = { StopMoving(); }
	on_or_create_state_fast_turning_1 = { SetAnimatedTurnDuration( 0.2 ); }
	on_or_create_state_fast_turning_0 = { SetAnimatedTurnDuration( 2.0 ); }
}
```

The brain's `shield` state is the phase shield: it attaches `brain/beam_shield/BrainBeamShield.ao` and plays `start` → `loop` → `end`, plus `beam_down_phase/epk/energy_epk.epk` on the held attachment. `envoy_shield` attaches `envoy/shield.ao` at `root_jntBnd` scaled 1.4. `despawn` adds `envoy/fadeout.epk`. `flappy_bird` attaches `brain/on_act/landed_dying_idle_01/rig.ao`.

### 4.3 Voidsand and invisible-fire target markers

`Voidsand.ot` is `extends "Metadata/Effects/Spells/ground_effects/VisibleServerGroundEffect"` — the ground telegraph for the void sand. The invisible-fire markers are six target dummies that all `extends "…/InvisibleFireMoveDaemonMavenTargetBase"`, which itself extends `Metadata/Monsters/InvisibleFire/InvisibleFire`; each is 200 bytes, i.e. pure instance markers with no animation of their own.

## 5. VFX catalogue

### 5.1 How a Maven effect is put together

Three file kinds chain together, and the chain is fully traceable:

1. **`.ao`** — an *animated object*: skeleton (`Art/particles/.../mb/*.ast`), animation table (`*.amd`), bone groups and a JSON `animations` block. Each animation is a list of timed events (`ParticleEffectEventType` → a `.pet`, sound events → a sound file). This is where timing lives.
2. **`.pet`** — one or more particle emitters: emitter shape, texture `.mat`, mesh, blend mode, colour, life, spawn rate.
3. **`.mat`** — the shader graph (e.g. `GlowAlpha`, `HDR`), i.e. whether it is additive/glowing and how bright.

Across all 231 `.pet` files the palette is overwhelmingly **cyan on additive blend** — the top colour is `(0,1,1,1)` (pure cyan) on 946 emitter instances, and `AdditiveBlend` appears 319 times. That is the visual signature of The Maven: teal/cyan celestial energy.

### 5.2 Folder-by-folder

#### `arena_bg/` — Arena background / cosmic skybox

| Rig (`.ao`) | default anim | animation events (time → particle) | referenced by |
|---|---|---|---|
| `arena_cosmic.ao` | `loop` | loop: 0.00s loop_fwdmidline.pet; 0.00s loop_circle.pet | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `weather.ao` | `loop` | _no particle events_ | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |

| Particle (`.pet`) | emitter | blend | colour | life | emit | pps | texture |
|---|---|---|---|---|---|---|---|
| `pet/loop_circle.pet` | CircleEmitter | AlphaTest | cyan | 8.0∞ | 1.0 | 123.121 | `small_debris.mat` |
| `pet/loop_fwdmidline.pet` | PointEmitter | AdditiveBlend | cyan | 8.0∞ | 1.0 | 0.278524 | `arena_cosmic_swirls.mat` |

#### `basic_projectile/` — Basic projectile

| Rig (`.ao`) | default anim | animation events (time → particle) | referenced by |
|---|---|---|---|
| `b_projectile.ao` | `projectile` | impact: 0.00s impact_midline.pet / projectile: 0.00s projectile_midline.pet  ♪ impact: Impact / projectile: Proj.loop.ogg | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |

| Particle (`.pet`) | emitter | blend | colour | life | emit | pps | texture |
|---|---|---|---|---|---|---|---|
| `pet/impact_midline.pet` | PointEmitter | AlphaBlend | cyan | 0.15 | 0.01 | 10.0 | `zoom_distort_2.mat` |
| `pet/impact_midline.pet` | PointEmitter | AlphaBlend | cyan | 0.2 | 0.01 | 10.0 | `warp_cirlce_3d.mat` |
| `pet/impact_midline.pet` | PointEmitter | AlphaTest | cyan | 0.15 | 0.01 | 1.91591 | `open_grad_core.mat` |
| `pet/impact_midline.pet` | SphereSurfaceEmitter | AlphaTest | cyan | 0.6 | 0.05 | 698.322 | `sparks.mat` |
| `pet/impact_midline.pet` | SphereSurfaceEmitter | AlphaTest | cyan | 0.6 | 0.05 | 698.322 | `sparks.mat` |
| `pet/impact_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.3 | 0.01 | 10.0 | `sphere_cosmic.mat` |
| `pet/projectile_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.75∞ | 0.01 | 10.5594 | `proj_tip.mat` |
| `pet/projectile_midline.pet` | PointEmitter | AlphaTest | cyan | 0.4∞ | 0.01 | 4.26573 | `open_grad_core.mat` |
| `pet/projectile_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.2∞ | 0.01 | 13.4088 | `pulses.mat` |

#### `basic_projectile2/` — Basic projectile (variant 2)

| Rig (`.ao`) | default anim | animation events (time → particle) | referenced by |
|---|---|---|---|
| `b_projectile2.ao` | `projectile` | impact: 0.00s impact_midline.pet / projectile: 0.00s projectile_midline.pet  ♪ impact: Impact / projectile: Proj.loop.ogg | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |

| Particle (`.pet`) | emitter | blend | colour | life | emit | pps | texture |
|---|---|---|---|---|---|---|---|
| `pet/impact_midline.pet` | PointEmitter | AlphaBlend | cyan | 0.15 | 0.01 | 10.0 | `zoom_distort_2.mat` |
| `pet/impact_midline.pet` | PointEmitter | AlphaBlend | cyan | 0.2 | 0.01 | 10.0 | `warp_cirlce_3d.mat` |
| `pet/impact_midline.pet` | PointEmitter | AlphaTest | cyan | 0.15 | 0.01 | 1.91591 | `core.mat` |
| `pet/impact_midline.pet` | SphereSurfaceEmitter | AlphaTest | cyan | 0.6 | 0.05 | 698.322 | `sparks.mat` |
| `pet/impact_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.3 | 0.01 | 10.0 | `sphere_cosmic.mat` |
| `pet/impact_midline.pet` | PointEmitter | AlphaTest | cyan | 0.6 | 0.05 | 698.322 | `sparks.mat` |
| `pet/impact_midline.pet` | PointEmitter | AlphaTest | cyan | 0.15 | 0.01 | 1568.49 | `purple_explode.mat` |
| `pet/impact_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.12 | 0.01 | 200.0 | `lightning_sphere02.mat` |
| `pet/projectile_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.75∞ | 0.01 | 10.5594 | `proj_tip_purple.mat` |
| `pet/projectile_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.4∞ | 0.01 | 9.73154 | `purple_grad_core.mat` |
| `pet/projectile_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.3∞ | 0.01 | 16.5369 | `poison_shimmer.mat` |
| `pet/projectile_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.12∞ | 2.0 | 7.82609 | `lightning_sphere02.mat` |

#### `bodyfx/` — Persistent body effect on the boss model

| Particle (`.pet`) | emitter | blend | colour | life | emit | pps | texture |
|---|---|---|---|---|---|---|---|
| `pet/idle_backfx.pet` | PointEmitter | AdditiveBlend | cyan | 2.0∞ | 1.0 | 0.962819 | `sunflare.mat` |
| `pet/idle_backfx.pet` | PointEmitter | AdditiveBlend | cyan | 2.0∞ | 1.0 | 1.09827 | `bloom_flare.mat` |
| `pet/idle_big_orbfx.pet` | PointEmitter | AdditiveBlend | cyan | 3.0∞ | 0.01 | 0.813112 | `sphere_cosmic.mat` |
| `pet/idle_hands.pet` | PointEmitter | AdditiveBlend | cyan | 5.0∞ | 1.0 | 1.84 | `air_trail.mat` |
| `pet/idle_hands.pet` | LineEmitter | AlphaBlend | cyan | 0.6∞ | 1.0 | 10.0 | `sparks_blue.mat` |
| `pet/idle_hands.pet` | LineEmitter | AlphaBlend | cyan | 1.0∞ | 1.0 | 5.15284 | `poison_shimmer.mat` |

#### `brain/` — The Maven's brain (second phase body)

| Rig (`.ao`) | default anim | animation events (time → particle) | referenced by |
|---|---|---|---|
| `arena_wide_explosion/wideexplosion.ao` | `once` | once: 0.00s bu_grdmidline.pet; 0.00s bu_midline.pet; 3.97s ping_midline.pet; 4.00s boom_grdmidline.pet; 4.00s boom_midline.pet; 4.03s boom_grdcircle.pet | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `beam_down_phase/rig.ao` | `loop` | loop: 0.00s loop_grdup.pet; 0.00s loop_start_sphere.pet; 0.00s loop_endline.pet; 0.00s loop_start_end.pet / start: 0.00s open_grdup.pet; 0.83s sphere_emit_start.pet; 2.26s open_start_end.pet; 2.26s open_endline.pet  ♪ loop: BeamDown.loop.ogg / start: BeamDownStart | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `beam_shield/brainbeamshield.ao` | `—` | loop: 0.00s grad.pet; 0.00s idle_grd.pet; 0.00s circle.pet  ♪ loop: BrainShield.loop.ogg, BrainShield.once.ogg | `mavenbrainboss.ot (.ot)`, `mavenbrainbossgauntlet.ot (.ot)` |
| `center_explosion/arena_explosion.ao` | `animate` | animate: 0.00s beam_down.pet; 0.17s beam_down_shock.pet; 3.96s impact_PTEmit.pet; 3.96s impact_small_PTEmit.pet; 4.00s impact_circle_01.pet; 4.11s impact_circle_01.pet; 4.20s impact_cylEmit.pet; 4.23s impact_circle_01.pet; 4.26s impact_circle.pet; 4.48s impact_circle_01.pet  ♪ animate: WideExpStart, WideExpBoom | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `decelerating_projectile/explode.ao` | `impact` | impact: 0.00s impact_ptEmit.pet; 0.10s impact_suck.pet / proj: 0.00s idle_ptEmit.pet  ♪ impact: DecelProjImpact / proj: DecelProj.loop.ogg | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `decelerating_projectile/rig.ao` | `—` | chargeup: 0.00s chargeup once.pet / proj: 0.00s idle_ptEmit.pet / proj_ground: 0.00s grd_slash.pet; 0.00s charge.pet / proj_transition: 0.00s proj_transition.pet; 0.62s proj_transition_ping.pet  ♪ chargeup: DecelProjStart / proj: DecelProj.loop.ogg / proj_ground: VoidZoneProj.loop.ogg / proj_transition: VoidZoneTransition, VoidZoneEnd | `mavenbrainvoidsanddaemon.act [act animated_object]` |
| `on_act/epic_proj_01/ao/rig.ao` | `animate` | animate: 0.22s orb_charge.pet; 0.22s grd_wake.pet; 0.22s circle.pet; 0.90s dir_shoot.pet  ♪ animate: EpicProjectileOnAct | `mavenbrainboss.act [act:Melee]`, `mavenbrainboss.act [act:SpellProjectileCold]` |
| `on_act/intro/ao/rig.ao` | `animate` | animate: 2.96s wind_box.pet; 4.10s start_shock.pet; 4.10s shock_circle.pet  ♪ animate: IntroOnAct | `mavenbrainboss.act [act:Emerge]` |
| `on_act/land_dying_01/rig.ao` | `land_dying_01` | land_dying_01: 2.20s poof_grdcircle.pet; 2.20s grd_boom_midline.pet / landed_dying_idle_01: 0.00s burst_midline.pet; 0.26s burst_midline.pet; 0.54s burst_midline.pet; 0.75s burst_midline.pet; 1.00s burst_midline.pet; 1.24s burst_midline.pet; 1.51s burst_midline.pet; 1.76s burst_midline.pet; 2.00s burst_midline.pet; 2.26s burst_midline.pet; 2.50s burst_midline.pet; 2.75s burst_midline.pet; 2.95s burst_midline.pet; 3.24s burst_midline.pet; 3.52s burst_midline.pet  ♪ land_dying_01: PoofOnAct | `mavenbrainboss.act [act:ChangeToStance2]` |
| `on_act/landed_dying_idle_01/rig.ao` | `landed_dying_idle_01` | landed_dying_idle_01: 0.00s burst_midline.pet; 0.26s burst_midline.pet; 0.54s burst_midline.pet; 0.75s burst_midline.pet; 1.00s burst_midline.pet; 1.24s burst_midline.pet; 1.51s burst_midline.pet; 1.76s burst_midline.pet; 2.00s burst_midline.pet; 2.26s burst_midline.pet; 2.50s burst_midline.pet; 2.75s burst_midline.pet; 2.95s burst_midline.pet; 3.24s burst_midline.pet; 3.52s burst_midline.pet  ♪ landed_dying_idle_01: ShockOnAct.loop.ogg | `mavenbrainboss.ot (.ot)`, `mavenbrainbossgauntlet.ot (.ot)` |
| `on_hit/ao/rig.ao` | `animate` | animate: 0.00s dir_hit.pet  ♪ animate: OnHit | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `projectile2/big_projectile.ao` | `projectile` | impact: 0.00s impact_midline.pet / projectile: 0.00s projectile_midline.pet  ♪ impact: FireImpact / projectile: Proj1.loop.ogg | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `projectile2/big_projectile_impact.ao` | `impact` | impact: 0.00s impact_midline.pet / projectile: 0.00s projectile_midline.pet  ♪ impact: Proj1End / projectile: FireStart.once.ogg, Fire.loop.ogg | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `projectiles/enraged_volatile_explode.ao` | `death` | death: 0.00s enraged_volatile_explode.pet / idle: 0.00s volatile_idle.pet / impact: 0.00s impact_midline.pet / projectile: 0.00s projectile_midline.pet / spellcast: 0.00s spellcast_top.pet  ♪ death: Proj2EnragedEnd / idle: Proj2.loop.ogg / impact: Proj2End / projectile: Proj2Small.loop.ogg / spellcast: Proj2Charge | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `projectiles/sml_projectile.ao` | `projectile` | death: 0.00s volatile_explode.pet / enraged_idle: 0.00s enraged_volatile_idle.pet / enraged_spellcast: 0.00s enraged_spellcast_top.pet / idle: 0.00s volatile_idle.pet / impact: 0.00s impact_midline.pet / projectile: 0.00s projectile_midline.pet / spellcast: 0.00s spellcast_top.pet  ♪ death: Proj2EnragedEnd / enraged_idle: Proj2Enraged.loop.ogg / enraged_spellcast: Proj2Charge / idle: Proj2.loop.ogg / impact: Proj2SmallEnd / projectile: Proj2Small.loop.ogg, Proj2Small.once.ogg / spellcast: Proj2Charge | `thecollectorbrainorbitdaemon.act [act animated_object]` |
| `projectiles/volatile_explode.ao` | `death` | death: 0.00s volatile_explode.pet / idle: 0.00s volatile_idle.pet / impact: 0.00s impact_midline.pet / projectile: 0.00s projectile_midline.pet / spellcast: 0.00s spellcast_top.pet  ♪ death: Proj2End / idle: Proj2.loop.ogg / impact: Proj2End / projectile: Proj2Small.loop.ogg / spellcast: Proj2Charge | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `rectangle_beam/rectbeam.ao` | `once` | once: 0.00s once_start_BU_01.pet; 0.00s once_start_sphere.pet; 0.98s once_fire_box.pet; 1.00s once_fire_01.pet; 1.00s beam_aftermath.pet  ♪ once: BeamRectStart, BeamRectExp | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `rectangle_beam2/rectbeam.ao` | `once` | once: 0.00s once_start_BU_01.pet; 1.20s suck_in.pet; 1.70s once_fire_01.pet  ♪ once: BeamRectStart, BeamRectExp | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `void_zone/rig.ao` | `loop` | fadein: 0.00s fadein_mid.pet / loop: 0.00s idle_mid.pet; 0.00s idle_circle.pet  ♪ fadein: VoidZoneStart / fadeout: VoidZoneEnd / loop: VoidZone.loop.ogg | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `void_zone/void_zone_ripple.ao` | `animate` | animate: 0.00s ripple_aura_ptEmit.pet; 0.00s ripple_aura_cyl.pet; 0.00s ripple_aura_circle.pet  ♪ animate: VoidZoneRipple.loop.ogg | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |

| Particle (`.pet`) | emitter | blend | colour | life | emit | pps | texture |
|---|---|---|---|---|---|---|---|
| `arena_wide_explosion/pet/boom_grdcircle.pet` | CircleEmitter | AlphaBlend | cyan | 1.0 | 0.1 | 969.138 | `smoke_2X2.mat` |
| `arena_wide_explosion/pet/boom_grdmidline.pet` | PointEmitter | AlphaTest | cyan | 0.15 | 0.01 | 1.91591 | `core_blast_sphere.mat` |
| `arena_wide_explosion/pet/boom_grdmidline.pet` | PointEmitter | Multiplicitive | cyan | 1.0 | 0.01 | 500.0 | `big_proj_tip.mat` |
| `arena_wide_explosion/pet/boom_grdmidline.pet` | PointEmitter | AdditiveBlend | cyan | 0.6 | 0.01 | 10.0 | `mars_ring.mat` |
| `arena_wide_explosion/pet/boom_grdmidline.pet` | PointEmitter | AdditiveBlend | cyan | 0.4 | 0.01 | 122.257 | `flare_sparks.mat` |
| `arena_wide_explosion/pet/boom_grdmidline.pet` | PointEmitter | AlphaBlend | cyan | 3.5 | 0.01 | 119.122 | `multi_wave02.mat` |
| `arena_wide_explosion/pet/boom_grdmidline.pet` | PointEmitter | AlphaTest | cyan | 0.65 | 0.01 | 361.998 | `cosmic_splash.mat` |
| `arena_wide_explosion/pet/boom_midline.pet` | PointEmitter | AlphaBlend | cyan | 0.2 | 0.01 | 10.0 | `zoom_distort_2.mat` |
| `arena_wide_explosion/pet/boom_midline.pet` | PointEmitter | AlphaBlend | cyan | 0.5 | 0.01 | 10.0 | `warp_cirlce_3d.mat` |
| `arena_wide_explosion/pet/boom_midline.pet` | PointEmitter | AlphaTest | cyan | 0.3 | 0.01 | 1.91591 | `core_blast_sphere.mat` |
| `arena_wide_explosion/pet/boom_midline.pet` | SphereEmitter | AlphaTest | cyan | 3.0 | 0.05 | 40000.0 | `sparks.mat` |
| `arena_wide_explosion/pet/boom_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.3 | 0.01 | 10.0 | `sphere_cosmic.mat` |
| `arena_wide_explosion/pet/boom_midline.pet` | PointEmitter | Multiplicitive | cyan | 0.75 | 0.01 | 500.0 | `big_proj_tip.mat` |
| `arena_wide_explosion/pet/boom_midline.pet` | PointEmitter | AlphaBlend | cyan | 0.6 | 0.01 | 3.42282 | `splash.mat` |
| `arena_wide_explosion/pet/boom_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.7 | 0.01 | 10.0 | `mars_ring.mat` |
| `arena_wide_explosion/pet/boom_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.6 | 0.01 | 10.0 | `waterdropcircledistortion2.mat` |
| `arena_wide_explosion/pet/boom_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.6 | 0.01 | 10.0 | `energy_sphere.mat` |
| `arena_wide_explosion/pet/ping_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.5 | 0.01 | 10.0 | `flare.mat` |
| `arena_wide_explosion/pet/ping_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.6 | 0.01 | 10.0 | `flare2.mat` |
| `arena_wide_explosion/pet/ping_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.45 | 0.01 | 10.0 | `sphere_shockwave.mat` |
| `beam_down_phase/pet/brain_particles.pet` | CylinderEmitter | — | cyan | 1.0∞ | 1.0 | 39.9488 | `circle_flare_add.mat` |
| `beam_down_phase/pet/brain_particles.pet` | PointEmitter | — | cyan | 0.04∞ | 0.01 | 45.1978 | `caustics.mat` |
| `beam_down_phase/pet/brain_particles.pet` | SphereEmitter | — | cyan | 2.0∞ | 1.0 | 20.0 | `fireSparks.mat` |
| `beam_down_phase/pet/loop_endline.pet` | PointEmitter | AlphaBlend | cyan | 0.3∞ | 1.0 | 5.43624 | `splash.mat` |
| `beam_down_phase/pet/loop_endline.pet` | PointEmitter | AlphaTest | cyan | 0.75∞ | 0.05 | 65.2675 | `sparks.mat` |
| `beam_down_phase/pet/loop_endline.pet` | PointEmitter | AlphaBlend | cyan | 0.5∞ | 1.0 | 5.77181 | `wisp.mat` |
| `beam_down_phase/pet/loop_endline.pet` | PointEmitter | AdditiveBlend | cyan | 1.0∞ | 1.0 | 20.0 | `shockwave.mat` |
| `beam_down_phase/pet/loop_endline.pet` | PointEmitter | AdditiveBlend | cyan | 3.0∞ | 1.0 | 7.65217 | `shimmer.mat` |
| `beam_down_phase/pet/loop_endline.pet` | PointEmitter | AdditiveBlend | cyan | 1.0∞ | 1.0 | 20.0 | `shockwave.mat` |
| `beam_down_phase/pet/loop_grdup.pet` | PointEmitter | AlphaBlend | cyan | 0.5∞ | 1.0 | 5.77181 | `wisp.mat` |
| `beam_down_phase/pet/loop_grdup.pet` | LineEmitter | AlphaBlend | cyan | 0.75∞ | 1.0 | 11.8792 | `wisp2.mat` |
| `beam_down_phase/pet/loop_grdup.pet` | PointEmitter | AdditiveBlend | cyan | 1.0∞ | 0.3 | 3.12938 | `sphere_web.mat` |
| `beam_down_phase/pet/loop_start_end.pet` | PointEmitter | — | cyan | 0.5∞ | 1.0 | 3.05677 | `core_beam.mat` |
| `beam_down_phase/pet/loop_start_end.pet` | PointEmitter | — | cyan | 0.3∞ | 1.0 | 6.30872 | `core.mat` |
| `beam_down_phase/pet/loop_start_end.pet` | PointEmitter | — | cyan | 0.3∞ | 1.0 | 10.0 | `zoom_distort_2.mat` |
| `beam_down_phase/pet/loop_start_end.pet` | PointEmitter | — | cyan | 0.5∞ | 0.6 | 20.0 | `wind_02.mat` |
| `beam_down_phase/pet/loop_start_end.pet` | PointEmitter | — | cyan | 0.3∞ | 0.01 | 15.3146 | `wide_spray.mat` |
| `beam_down_phase/pet/loop_start_end.pet` | PointEmitter | — | cyan | 0.3∞ | 0.01 | 15.3146 | `wide_spray.mat` |
| `beam_down_phase/pet/loop_start_end.pet` | PointEmitter | — | cyan | 1.0∞ | 0.05 | 65.2675 | `sparks.mat` |
| `beam_down_phase/pet/loop_start_end.pet` | PointEmitter | — | cyan | 0.15∞ | 0.01 | 15.3146 | `wide_spray.mat` |
| `beam_down_phase/pet/loop_start_end.pet` | PointEmitter | — | cyan | 2.0∞ | 1.0 | 2.79476 | `air_trail.mat` |
| `beam_down_phase/pet/loop_start_end.pet` | LineEmitter | — | cyan | 1.0∞ | 1.0 | 20.0 | `fireSparks.mat` |
| `beam_down_phase/pet/loop_start_sphere.pet` | PointEmitter | AlphaBlend | cyan | 0.75∞ | 1.0 | 5.43624 | `splash.mat` |
| `beam_down_phase/pet/open_endline.pet` | PointEmitter | AlphaBlend | cyan | 0.3 | 0.2 | 5.43624 | `splash.mat` |
| `beam_down_phase/pet/open_endline.pet` | PointEmitter | AlphaTest | cyan | 0.75 | 0.2 | 16.8644 | `sparks.mat` |
| `beam_down_phase/pet/open_endline.pet` | PointEmitter | AlphaBlend | cyan | 0.5 | 0.1 | 26.7248 | `wisp.mat` |
| `beam_down_phase/pet/open_grdup.pet` | PointEmitter | — | cyan | 0.5 | 1.0 | 5.77181 | `wisp.mat` |
| `beam_down_phase/pet/open_grdup.pet` | LineEmitter | — | cyan | 0.75 | 1.0 | 11.8792 | `wisp2.mat` |
| `beam_down_phase/pet/open_grdup.pet` | PointEmitter | — | cyan | 0.65 | 0.01 | 3.6 | `influence_ringwave.mat` |
| `beam_down_phase/pet/open_grdup.pet` | PointEmitter | — | cyan | 0.65 | 0.01 | 300.0 | `nuke_Base_add.mat` |
| `beam_down_phase/pet/open_grdup.pet` | PointEmitter | — | cyan | 1.0 | 0.01 | 2000.0 | `goldSparks.mat` |
| `beam_down_phase/pet/open_grdup.pet` | PointEmitter | — | cyan | 0.5 | 0.01 | 107.337 | `caustics.mat` |
| `beam_down_phase/pet/open_grdup.pet` | PointEmitter | — | cyan | 1.54 | 0.08 | 20.0 | `air_shockwave.mat` |
| `beam_down_phase/pet/open_grdup.pet` | PointEmitter | — | cyan | 1.0 | 0.3 | 3.12938 | `sphere_web.mat` |
| `beam_down_phase/pet/open_start_end.pet` | PointEmitter | AdditiveBlend | cyan | 0.3 | 1.0 | 6.30872 | `core.mat` |
| `beam_down_phase/pet/open_start_end.pet` | PointEmitter | AlphaTest | cyan | 0.5 | 0.6 | 20.0 | `wind_02.mat` |
| `beam_down_phase/pet/open_start_end.pet` | PointEmitter | AdditiveBlend | cyan | 0.3 | 0.01 | 15.3146 | `wide_spray.mat` |
| `beam_down_phase/pet/open_start_end.pet` | PointEmitter | Multiplicitive | cyan | 0.3 | 0.01 | 15.3146 | `wide_spray.mat` |
| `beam_down_phase/pet/open_start_end.pet` | SphereSurfaceEmitter | AlphaTest | cyan | 0.5 | 0.05 | 1080.54 | `sparks.mat` |
| `beam_down_phase/pet/open_start_end.pet` | PointEmitter | AlphaBlend | cyan | 0.15 | 1.0 | 10.0 | `zoom_distort_2.mat` |
| `beam_down_phase/pet/open_start_end.pet` | PointEmitter | AlphaBlend | cyan | 0.2 | 1.0 | 10.0 | `warp_cirlce_3d.mat` |
| `beam_down_phase/pet/open_start_end.pet` | PointEmitter | AdditiveBlend | cyan | 0.5 | 1.0 | 3.05677 | `core_beam.mat` |
| `beam_down_phase/pet/open_start_end.pet` | PointEmitter | AdditiveBlend | cyan | 2.0 | 1.0 | 2.79476 | `air_trail.mat` |
| `beam_down_phase/pet/open_start_end.pet` | PointEmitter | AdditiveBlend | cyan | 0.5 | 0.01 | 11.3537 | `blue_lens_flare_fire.mat` |
| `beam_down_phase/pet/open_start_end.pet` | PointEmitter | AlphaBlend | cyan | 0.6 | 0.01 | 20.0 | `cloud_noise02.mat` |
| `beam_down_phase/pet/open_start_end.pet` | PointEmitter | AlphaBlend | cyan | 0.6 | 0.01 | 3.6 | `influence_ringwave.mat` |
| `beam_down_phase/pet/open_start_end.pet` | PointEmitter | AlphaBlend | cyan | 0.6 | 0.01 | 10.0 | `nova_aoe_water.mat` |
| `beam_down_phase/pet/open_start_end.pet` | PointEmitter | AlphaTest | cyan | 0.6 | 0.01 | 344.132 | `hires_shockwave.mat` |
| `beam_down_phase/pet/open_start_end.pet` | PointEmitter | AlphaBlend | cyan | 0.5 | 0.01 | 11.718 | `caustics.mat` |
| `beam_down_phase/pet/open_start_end.pet` | PointEmitter | AdditiveBlend | cyan | 1.0 | 0.01 | 10.0 | `energy.mat` |
| `beam_down_phase/pet/sphere_emit_start.pet` | PointEmitter | AlphaBlend | cyan | 0.6 | 1.3 | 28.1768 | `blink_spiral.mat` |
| `beam_down_phase/pet/sphere_emit_start.pet` | PointEmitter | AlphaTest | cyan | 1.5 | 1.3 | 6.18785 | `trail_3_15.mat` |
| `beam_down_phase/pet/sphere_emit_start.pet` | PointEmitter | AlphaBlend | cyan | 0.3 | 1.3 | 20.0 | `cloud_noise02.mat` |
| `beam_down_phase/pet/sphere_emit_start.pet` | PointEmitter | AlphaBlend | cyan | 0.25 | 1.3 | 17.2376 | `black_trail.mat` |
| `beam_down_phase/pet/sphere_emit_start.pet` | PointEmitter | AdditiveBlend | cyan | 0.35 | 1.3 | 8.72928 | `sphere_cosmic.mat` |
| `beam_shield/pet/circle.pet` | CircleEmitter | AdditiveBlend | cyan | 0.6∞ | 0.01 | 65.9389 | `treasure_bits_at.mat` |
| `beam_shield/pet/circle.pet` | CircleEmitter | DownScaledAlphaBlend | cyan | 3.0∞ | 0.1 | 14.8833 | `blur_dust.mat` |
| `beam_shield/pet/grad.pet` | PointEmitter | AdditiveBlend | cyan | 1.0∞ | 1.0 | 1.31004 | `grad_light.mat` |
| `beam_shield/pet/grad.pet` | PointEmitter | AdditiveBlend | cyan | 1.0∞ | 1.0 | 1.31004 | `light_01.mat` |
| `beam_shield/pet/idle_grd.pet` | PointEmitter | AlphaBlend | cyan | 2.0∞ | 0.01 | 2.95302 | `space_floor_purple.mat` |
| `beam_shield/pet/idle_grd.pet` | SphereSurfaceEmitter | AlphaTest | cyan | 1.75∞ | 0.05 | 33.7916 | `sparks.mat` |
| `beam_shield/pet/idle_grd.pet` | PointEmitter | AdditiveBlend | cyan | 2.0∞ | 1.0 | 1.48472 | `sphere_refract.mat` |
| `beam_shield/pet/idle_grd.pet` | PointEmitter | AdditiveBlend | cyan | 3.0∞ | 0.1 | 0.576648 | `swirl_fancy.mat` |
| `beam_shield/pet/idle_grd.pet` | PointEmitter | AlphaTest | cyan | 2.58∞ | 1.0 | 0.960698 | `trail_3_15.mat` |
| `beam_shield/pet/idle_grd.pet` | PointEmitter | AdditiveBlend | cyan | 1.54∞ | 0.08 | 8.20961 | `air_shockwave.mat` |
| `bodyfx/pet/frameupper.pet` | LineEmitter | AdditiveBlend | cyan | 2.5∞ | 1.0 | 5.73913 | `black_wisps.mat` |
| `center_explosion/pet/beam_down.pet` | PointEmitter | AdditiveBlend | cyan | 0.3 | 3.7 | 13.9738 | `energy_beam.mat` |
| `center_explosion/pet/beam_down.pet` | PointEmitter | AdditiveBlend | cyan | 0.6 | 3.3 | 6.11354 | `sphere_web.mat` |
| `center_explosion/pet/beam_down.pet` | PointEmitter | AdditiveBlend | cyan | 2.0 | 3.3 | 2.79476 | `air_trail.mat` |
| `center_explosion/pet/beam_down.pet` | PointEmitter | AdditiveBlend | cyan | 0.35 | 4.0 | 8.72928 | `sphere_cosmic.mat` |
| `center_explosion/pet/beam_down.pet` | PointEmitter | AlphaTest | cyan | 0.8 | 4.0 | 6.18785 | `trail_3_15.mat` |
| `center_explosion/pet/beam_down.pet` | PointEmitter | AdditiveBlend | cyan | 0.3 | 3.8 | 11.3537 | `blue_lens_flare_fire.mat` |
| `center_explosion/pet/beam_down.pet` | PointEmitter | AlphaBlend | cyan | 0.512 | 3.8 | 15.1965 | `cloud_noise02.mat` |
| `center_explosion/pet/beam_down.pet` | PointEmitter | AlphaBlend | cyan | 0.306 | 4.0 | 12.6638 | `black_trail.mat` |
| `center_explosion/pet/beam_down.pet` | PointEmitter | AlphaTest | cyan | 0.5 | 3.6 | 15.3712 | `nuke_Base_add.mat` |
| `center_explosion/pet/beam_down.pet` | SphereSurfaceEmitter | AdditiveBlend | cyan | 0.6 | 4.0 | 52.4397 | `sparks_charge.mat` |
| `center_explosion/pet/beam_down.pet` | PointEmitter | AdditiveBlend | cyan | 0.3 | 3.7 | 13.9738 | `energy_beam.mat` |
| `center_explosion/pet/beam_down_shock.pet` | PointEmitter | AdditiveBlend | cyan | 1.54 | 3.5 | 9.17031 | `air_shockwave.mat` |
| `center_explosion/pet/beam_down_shock.pet` | PointEmitter | AlphaBlend | cyan | 0.6 | 3.8 | 16.6459 | `scream.mat` |
| `center_explosion/pet/beam_down_shock.pet` | PointEmitter | AlphaBlend | cyan | 0.6 | 3.6 | 7.9476 | `nova_aoe_water.mat` |
| `center_explosion/pet/beam_down_shock.pet` | PointEmitter | AlphaBlend | cyan | 0.6 | 3.6 | 7.9476 | `shim_radial.mat` |
| `center_explosion/pet/beam_down_shock.pet` | PointEmitter | AdditiveBlend | cyan | 0.15 | 5.0 | 27.5983 | `lens_flare.mat` |
| `center_explosion/pet/impact_circle.pet` | CircleEmitter | DownScaledAlphaBlend | cyan | 2.0 | 0.1 | 378.698 | `blur_dust.mat` |
| `center_explosion/pet/impact_circle_01.pet` | CircleEmitter | AdditiveBlend | cyan | 3.0 | 0.01 | 720.524 | `treasure_bits_at.mat` |
| `center_explosion/pet/impact_circle_01.pet` | CircleEmitter | DownScaledAlphaBlend | cyan | 3.0 | 0.1 | 378.698 | `blur_dust.mat` |
| `center_explosion/pet/impact_circle_01.pet` | CircleEmitter | AlphaBlend | cyan | 2.0 | 0.01 | 600.0 | `orb_rings_explode.mat` |
| `center_explosion/pet/impact_circle_01.pet` | CircleEmitter | AlphaBlend | cyan | 2.0 | 0.01 | 600.0 | `orb_rings_explode.mat` |
| `center_explosion/pet/impact_cylemit.pet` | CylinderEmitter | AdditiveBlend | cyan | 4.0 | 1.0 | 109.17 | `sparks.mat` |
| `center_explosion/pet/impact_cylemit.pet` | CylinderEmitter | AdditiveBlend | cyan | 4.0 | 1.0 | 121.397 | `sparks_blue.mat` |
| `center_explosion/pet/impact_ptemit.pet` | PointEmitter | AlphaBlend | cyan | 0.5 | 0.01 | 107.337 | `caustics.mat` |
| `center_explosion/pet/impact_ptemit.pet` | PointEmitter | AdditiveBlend | cyan | 1.54 | 0.08 | 20.0 | `air_shockwave.mat` |
| `center_explosion/pet/impact_ptemit.pet` | PointEmitter | AdditiveBlend | cyan | 0.6 | 0.01 | 410.922 | `lightup.mat` |
| `center_explosion/pet/impact_ptemit.pet` | PointEmitter | AlphaTest | cyan | 1.0 | 0.01 | 3759.83 | `gold_debris.mat` |
| `center_explosion/pet/impact_ptemit.pet` | PointEmitter | AdditiveBlend | cyan | 0.2 | 0.01 | 2000.0 | `sparkles.mat` |
| `center_explosion/pet/impact_ptemit.pet` | PointEmitter | AlphaTest | cyan | 0.6 | 0.01 | 600.0 | `nuke_Base_add.mat` |
| `center_explosion/pet/impact_ptemit.pet` | PointEmitter | AdditiveBlend | cyan | 1.54 | 0.08 | 20.0 | `waterdropcircledistortion2.mat` |
| `center_explosion/pet/impact_ptemit.pet` | PointEmitter | AdditiveBlend | cyan | 0.35 | 0.01 | 200.0 | `flash_ring.mat` |
| `center_explosion/pet/impact_ptemit.pet` | PointEmitter | AlphaBlend | cyan | 7.0 | 0.01 | 119.122 | `multi_wave02.mat` |
| `center_explosion/pet/impact_ptemit.pet` | LineEmitter | AlphaTest | cyan | 1.5 | 0.05 | 80.3789 | `packed_space.mat` |
| `center_explosion/pet/impact_ptemit.pet` | PointEmitter | AlphaTest | cyan | 0.8 | 0.1 | 500.0 | `spark1.mat` |
| `center_explosion/pet/impact_ptemit.pet` | PointEmitter | AdditiveBlend | cyan | 0.7 | 0.01 | 3.5412 | `fresnel_spehere.mat` |
| `center_explosion/pet/impact_ptemit.pet` | PointEmitter | AlphaTest | cyan | 0.35 | 0.01 | 361.998 | `cosmic_splash.mat` |
| `center_explosion/pet/impact_ptemit.pet` | PointEmitter | Multiplicitive | cyan | 3.0 | 0.01 | 200.0 | `center_blur_multi.mat` |
| `center_explosion/pet/impact_ptemit.pet` | PointEmitter | AlphaBlend | cyan | 0.6 | 0.01 | 300.0 | `scream.mat` |
| `center_explosion/pet/impact_ptemit.pet` | PointEmitter | AlphaBlend | cyan | 0.45 | 0.01 | 200.0 | `nova_aoe_water.mat` |
| `center_explosion/pet/impact_small_ptemit.pet` | PointEmitter | AdditiveBlend | cyan | 0.15 | 0.01 | 1.91591 | `core_flare.mat` |
| `center_explosion/pet/impact_small_ptemit.pet` | PointEmitter | AdditiveBlend | cyan | 0.2 | 0.01 | 122.257 | `flare_sparks.mat` |
| `center_explosion/pet/impact_small_ptemit.pet` | PointEmitter | AdditiveBlend | cyan | 0.6 | 0.01 | 10.0 | `mars_ring.mat` |
| `decelerating_projectile/pet/charge.pet` | PointEmitter | AdditiveBlend | cyan | 0.8∞ | 1.0 | 8.34783 | `shockwave.mat` |
| `decelerating_projectile/pet/charge.pet` | PointEmitter | AdditiveBlend | cyan | 3.0∞ | 1.0 | 7.65217 | `shimmer.mat` |
| `decelerating_projectile/pet/charge.pet` | LineEmitter | AdditiveBlend | cyan | 0.6∞ | 1.0 | 62.8821 | `sparkles_blue.mat` |
| `decelerating_projectile/pet/chargeup once.pet` | PointEmitter | AlphaBlend | cyan | 0.306 | 0.8 | 12.6638 | `black_trail.mat` |
| `decelerating_projectile/pet/chargeup once.pet` | PointEmitter | AlphaBlend | cyan | 0.5 | 1.0 | 20.0 | `cloud_core.mat` |
| `decelerating_projectile/pet/chargeup once.pet` | PointEmitter | AlphaBlendNoGI | cyan | 0.6 | 1.0 | 3.23144 | `chaos_power.mat` |
| `decelerating_projectile/pet/chargeup once.pet` | PointEmitter | AdditiveBlend | grey | 0.6 | 0.5 | 22.7074 | `air_shockwave_soft.mat` |
| `decelerating_projectile/pet/chargeup once.pet` | PointEmitter | AlphaBlend | cyan | 0.6 | 0.8 | 8.99563 | `wave_grd.mat` |
| `decelerating_projectile/pet/chargeup once.pet` | PointEmitter | AlphaBlend | cyan | 0.6 | 1.0 | 21.5692 | `suck_8x8.mat` |
| `decelerating_projectile/pet/chargeup once.pet` | SphereSurfaceEmitter | AdditiveBlend | cyan | 0.6 | 1.0 | 62.8821 | `sparkles.mat` |
| `decelerating_projectile/pet/chargeup once.pet` | PointEmitter | AdditiveBlend | cyan | 1.0 | 0.01 | 200.0 | `flash_ring.mat` |
| `decelerating_projectile/pet/chargeup once.pet` | PointEmitter | AdditiveBlend | cyan | 1.0 | 0.01 | 200.0 | `flash_ring.mat` |
| `decelerating_projectile/pet/grd_slash.pet` | PointEmitter | AlphaTest | cyan | 1.0∞ | 1.0 | 2.27074 | `alpha_base.mat` |
| `decelerating_projectile/pet/grd_slash.pet` | PointEmitter | AlphaBlend | cyan | 1.0∞ | 1.0 | 6.0262 | `cloud_core.mat` |
| `decelerating_projectile/pet/grd_slash.pet` | PointEmitter | AlphaBlendNoGI | cyan | 2.0∞ | 1.0 | 3.23144 | `chaos_power.mat` |
| `decelerating_projectile/pet/grd_slash.pet` | PointEmitter | AdditiveBlend | cyan | 0.3∞ | 1.0 | 7.77293 | `blue_lens_flare.mat` |
| `decelerating_projectile/pet/idle_ptemit.pet` | PointEmitter | AlphaBlend | cyan | 1.0∞ | 1.0 | 6.0262 | `cloud_core.mat` |
| `decelerating_projectile/pet/idle_ptemit.pet` | PointEmitter | AlphaBlendNoGI | cyan | 2.0∞ | 1.0 | 3.23144 | `chaos_power.mat` |
| `decelerating_projectile/pet/idle_ptemit.pet` | SphereSurfaceEmitter | AlphaTest | cyan | 1.0∞ | 0.01 | 16.4611 | `rock_debris.mat` |
| `decelerating_projectile/pet/idle_ptemit.pet` | PointEmitter | AdditiveBlend | cyan | 1.0∞ | 1.0 | 4.71616 | `point_release_add.mat` |
| `decelerating_projectile/pet/idle_ptemit.pet` | PointEmitter | AlphaBlend | cyan | 0.1∞ | 1.0 | 59.6592 | `black_hole_field.mat` |
| `decelerating_projectile/pet/idle_ptemit.pet` | PointEmitter | AlphaTest | cyan | 1.0∞ | 1.0 | 1.74672 | `fire_ring.mat` |
| `decelerating_projectile/pet/impact_ptemit.pet` | PointEmitter | AlphaBlend | cyan | 0.65 | 0.01 | 3.6 | `influence_ringwave_yellow.mat` |
| `decelerating_projectile/pet/impact_ptemit.pet` | PointEmitter | AlphaBlend | cyan | 0.15 | 0.01 | 10.0 | `zoom_distort_2.mat` |
| `decelerating_projectile/pet/impact_ptemit.pet` | PointEmitter | AlphaBlendNoGI | cyan | 1.0 | 0.01 | 200.0 | `chaos_power.mat` |
| `decelerating_projectile/pet/impact_ptemit.pet` | PointEmitter | AlphaTest | cyan | 1.0 | 0.05 | 698.322 | `sparks.mat` |
| `decelerating_projectile/pet/impact_ptemit.pet` | PointEmitter | AlphaBlend | cyan | 0.15 | 0.01 | 10.0 | `caustics.mat` |
| `decelerating_projectile/pet/impact_ptemit.pet` | PointEmitter | AlphaTest | cyan | 0.5 | 0.1 | 15.1304 | `nuke_Base_add.mat` |
| `decelerating_projectile/pet/impact_ptemit.pet` | PointEmitter | AdditiveBlend | cyan | 1.0 | 0.08 | 20.0 | `air_shockwave.mat` |
| `decelerating_projectile/pet/impact_ptemit.pet` | PointEmitter | AlphaTest | cyan | 1.0 | 0.01 | 2554.59 | `gold_debris.mat` |
| `decelerating_projectile/pet/impact_ptemit.pet` | SphereSurfaceEmitter | AdditiveBlend | cyan | 0.2 | 0.01 | 2000.0 | `sparkles.mat` |
| `decelerating_projectile/pet/impact_suck.pet` | PointEmitter | AdditiveBlend | grey | 2.0 | 0.01 | 200.0 | `air_shockwave_soft.mat` |
| `decelerating_projectile/pet/impact_suck.pet` | PointEmitter | AlphaBlend | cyan | 1.0 | 1.0 | 8.99563 | `wave_grd.mat` |
| `decelerating_projectile/pet/proj_transition.pet` | PointEmitter | AlphaTest | cyan | 0.1 | 0.6 | 20.0 | `alpha_base.mat` |
| `decelerating_projectile/pet/proj_transition.pet` | PointEmitter | AlphaBlend | cyan | 0.2 | 0.6 | 18.2533 | `cloud_core.mat` |
| `decelerating_projectile/pet/proj_transition.pet` | PointEmitter | AlphaBlend | cyan | 0.4 | 0.6 | 21.5692 | `suck_8x8.mat` |
| `decelerating_projectile/pet/proj_transition.pet` | PointEmitter | AlphaBlend | cyan | 1.0 | 0.01 | 401.747 | `cloud_core.mat` |
| `decelerating_projectile/pet/proj_transition.pet` | PointEmitter | AdditiveBlend | cyan | 0.5 | 0.6 | 8.73363 | `air_shockwave.mat` |
| `decelerating_projectile/pet/proj_transition.pet` | PointEmitter | AdditiveBlend | cyan | 0.5 | 0.6 | 16.5909 | `plasma_wave.mat` |
| `decelerating_projectile/pet/proj_transition_ping.pet` | PointEmitter | AdditiveBlend | cyan | 0.3 | 1.0 | 7.77293 | `blue_lens_flare.mat` |
| `decelerating_projectile/pet/proj_transition_ping.pet` | PointEmitter | AdditiveBlend | cyan | 0.6 | 0.01 | 200.0 | `flash_ring.mat` |
| `decelerating_projectile/pet/proj_transition_ping.pet` | PointEmitter | AlphaBlend | cyan | 1.0 | 1.0 | 6.0262 | `cloud_core.mat` |
| `decelerating_projectile/pet/proj_transition_ping.pet` | PointEmitter | AlphaTest | cyan | 1.0 | 1.0 | 2.27074 | `alpha_base.mat` |
| `decelerating_projectile/pet/proj_transition_ping.pet` | PointEmitter | AlphaBlendNoGI | cyan | 2.0 | 1.0 | 3.23144 | `chaos_power.mat` |
| `decelerating_projectile/pet/proj_transition_ping.pet` | LineEmitter | AdditiveBlend | cyan | 0.6 | 0.01 | 2000.0 | `sparkles_blue.mat` |
| `decelerating_projectile/pet/proj_transition_ping.pet` | PointEmitter | AdditiveBlend | cyan | 0.2 | 0.01 | 7.77293 | `blue_lens_flare.mat` |
| `decelerating_projectile/pet/proj_transition_ping.pet` | PointEmitter | AdditiveBlend | cyan | 0.18 | 0.01 | 10.0 | `flare02_5x5.mat` |
| `on_act/epic_barrage_01/pet/bu_midline.pet` | PointEmitter | AlphaBlend | cyan | 0.6 | 1.0 | 19.2537 | `suck01_8x8.mat` |
| `on_act/epic_barrage_01/pet/bu_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.2 | 1.0 | 8.05369 | `charging_core.mat` |
| `on_act/epic_barrage_01/pet/bu_midline.pet` | PointEmitter | AlphaBlend | cyan | 0.512 | 1.5 | 20.0 | `cloud_noise02.mat` |
| `on_act/epic_barrage_01/pet/bu_midline.pet` | PointEmitter | AlphaTest | cyan | 0.5 | 0.9 | 12.6638 | `black_trail.mat` |
| `on_act/epic_barrage_01/pet/bu_midline.pet` | PointEmitter | AlphaBlend | cyan | 0.2 | 1.6 | 10.0 | `zoom_distort_2.mat` |
| `on_act/epic_barrage_01/pet/bu_midline.pet` | PointEmitter | AlphaBlend | cyan | 0.3 | 1.6 | 7.11409 | `warp_cirlce_3d.mat` |
| `on_act/epic_barrage_01/pet/fire_midline.pet` | PointEmitter | AlphaTest | cyan | 1.0 | 0.05 | 327.181 | `sparks.mat` |
| `on_act/epic_barrage_01/pet/fire_midline.pet` | PointEmitter | AlphaBlend | cyan | 0.2 | 0.01 | 10.0 | `warp_cirlce_3d.mat` |
| `on_act/epic_barrage_01/pet/fire_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.15 | 0.01 | 1.91591 | `open_grad_core.mat` |
| `on_act/epic_barrage_01/pet/fire_midline.pet` | PointEmitter | Multiplicitive | cyan | 1.25 | 0.01 | 174.497 | `big_proj_tip.mat` |
| `on_act/epic_barrage_01/pet/fire_midline.pet` | PointEmitter | AlphaBlend | cyan | 0.3 | 0.05 | 85.5705 | `scream.mat` |
| `on_act/epic_barrage_01/pet/fire_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.5 | 0.01 | 83.8926 | `proj_tip.mat` |
| `on_act/epic_proj_01/pet/circle.pet` | CircleEmitter | AlphaBlend | cyan | 1.0 | 0.65 | 200.0 | `blur_dust.mat` |
| `on_act/epic_proj_01/pet/dir_shoot.pet` | PointEmitter | AlphaBlend | cyan | 0.15 | 0.01 | 142.795 | `warp_cirlce_3d_line.mat` |
| `on_act/epic_proj_01/pet/dir_shoot.pet` | PointEmitter | AlphaBlend | cyan | 0.6 | 0.01 | 16.6459 | `scream.mat` |
| `on_act/epic_proj_01/pet/dir_shoot.pet` | PointEmitter | AlphaTest | cyan | 0.8 | 0.1 | 207.424 | `spark1.mat` |
| `on_act/epic_proj_01/pet/dir_shoot.pet` | PointEmitter | AlphaTest | cyan | 0.1 | 0.01 | 142.795 | `energy.mat` |
| `on_act/epic_proj_01/pet/dir_shoot.pet` | PointEmitter | AlphaTest | cyan | 0.6 | 0.01 | 791.289 | `azure_impact.mat` |
| `on_act/epic_proj_01/pet/grd_wake.pet` | PointEmitter | AdditiveBlend | cyan | 0.6 | 0.6 | 20.0 | `air_shockwave.mat` |
| `on_act/epic_proj_01/pet/grd_wake.pet` | PointEmitter | AdditiveBlend | cyan | 0.6 | 0.6 | 43.6681 | `plated_ring_add.mat` |
| `on_act/epic_proj_01/pet/orb_charge.pet` | PointEmitter | AlphaBlend | cyan | 0.2 | 0.5 | 26.6572 | `black_trail.mat` |
| `on_act/epic_proj_01/pet/orb_charge.pet` | PointEmitter | AlphaBlend | cyan | 0.35 | 0.4 | 20.0 | `cloud_core.mat` |
| `on_act/epic_proj_01/pet/orb_charge.pet` | PointEmitter | AdditiveBlend | cyan | 0.6 | 0.01 | 200.0 | `flash_ring.mat` |
| `on_act/epic_proj_01/pet/orb_charge.pet` | PointEmitter | AlphaBlend | cyan | 0.6 | 0.6 | 7.9476 | `nova_aoe_water.mat` |
| `on_act/intro/pet/shock_circle.pet` | CircleEmitter | DownScaledAlphaBlend | cyan | 2.0 | 6.0 | 14.6458 | `blur_dust.mat` |
| `on_act/intro/pet/start_charge.pet` | AxisAlignedBoxEmitter | AdditiveBlend | cyan | 1.5 | 3.5 | 15.8011 | `neuron02_5x5.mat` |
| `on_act/intro/pet/start_shock.pet` | PointEmitter | AdditiveBlend | cyan | 1.0 | 6.0 | 9.83425 | `air_shockwave.mat` |
| `on_act/intro/pet/start_shock.pet` | PointEmitter | AlphaBlend | cyan | 0.5 | 6.0 | 17.7907 | `caustics.mat` |
| `on_act/intro/pet/wind_box.pet` | AxisAlignedBoxEmitter | DownScaledAlphaBlend | cyan | 1.5 | 2.0 | 23.0148 | `blur_dust.mat` |
| `on_act/intro/pet/wind_box.pet` | AxisAlignedBoxEmitter | AdditiveBlend | cyan | 1.5 | 2.0 | 33.1492 | `treasure_bits_at.mat` |
| `on_act/land_dying_01/pet/grd_boom_midline.pet` | PointEmitter | AlphaBlend | cyan | 0.15 | 0.01 | 10.0 | `zoom_distort_2.mat` |
| `on_act/land_dying_01/pet/grd_boom_midline.pet` | PointEmitter | AlphaBlend | cyan | 0.3 | 0.01 | 10.0 | `warp_cirlce_3d.mat` |
| `on_act/land_dying_01/pet/poof_grdcircle.pet` | CircleEmitter | AlphaBlend | cyan | 1.0 | 0.1 | 969.138 | `smoke_2X2.mat` |
| `on_act/landed_dying_idle_01/pet/burst_midline.pet` | PointEmitter | AlphaTest | cyan | 0.15 | 0.6 | 7.51678 | `lightning_sphere02.mat` |
| `on_act/landed_dying_idle_01/pet/burst_midline.pet` | SphereSurfaceEmitter | AlphaTest | cyan | 0.1 | 0.6 | 14.7399 | `lightning2.mat` |
| `on_hit/pet/dir_hit.pet` | PointEmitter | AlphaBlend | cyan | 0.25 | 0.01 | 702.183 | `energy_streak.mat` |
| `on_hit/pet/dir_hit.pet` | PointEmitter | Addablend | cyan | 0.5 | 0.01 | 476.856 | `coreWave.mat` |
| `on_hit/pet/dir_hit.pet` | PointEmitter | AdditiveBlend | cyan | 0.15 | 0.01 | 41.311 | `intimidatingFlare_5x5.mat` |
| `on_hit/pet/dir_hit.pet` | PointEmitter | AlphaTestNoGI | cyan | 1.0 | 0.01 | 1513.1 | `sparkling.mat` |
| `on_hit/pet/dir_hit.pet` | PointEmitter | AlphaBlend | cyan | 0.1 | 0.01 | 10.0 | `caustics_weak.mat` |
| `on_hit/pet/dir_hit.pet` | PointEmitter | AlphaBlend | cyan | 0.6 | 0.01 | 16.6459 | `scream.mat` |
| `on_hit/pet/dir_hit.pet` | PointEmitter | AlphaTest | cyan | 0.15 | 0.01 | 609.17 | `azure_impact.mat` |
| `projectile2/pet/enraged_spellcast_top.pet` | PointEmitter | AlphaTest | cyan | 0.3 | 1.0 | 16.018 | `nuke_Base_purple.mat` |
| `projectile2/pet/enraged_spellcast_top.pet` | PointEmitter | AdditiveBlend | cyan | 0.3 | 1.0 | 7.68559 | `sphere_cosmic_purple.mat` |
| `projectile2/pet/enraged_spellcast_top.pet` | SphereSurfaceEmitter | AlphaTestNoGI | cyan | 1.5 | 1.0 | 20.5868 | `sparks.mat` |
| `projectile2/pet/enraged_spellcast_top.pet` | PointEmitter | AlphaBlendNoGI | cyan | 0.5 | 1.0 | 3.93013 | `purple_power.mat` |
| `projectile2/pet/enraged_spellcast_top.pet` | PointEmitter | AdditiveBlend | cyan | 0.12 | 1.0 | 14.7598 | `lightning_sphere02.mat` |
| `projectile2/pet/enraged_volatile_explode.pet` | PointEmitter | AlphaBlend | cyan | 0.65 | 0.01 | 3.6 | `influence_ringwave_purple.mat` |
| `projectile2/pet/enraged_volatile_explode.pet` | PointEmitter | AlphaTest | cyan | 0.1 | 0.01 | 1.91591 | `purple_grad_core.mat` |
| `projectile2/pet/enraged_volatile_explode.pet` | PointEmitter | AlphaBlend | cyan | 0.15 | 0.01 | 10.0 | `zoom_distort_2.mat` |
| `projectile2/pet/enraged_volatile_explode.pet` | PointEmitter | AdditiveBlend | cyan | 0.3 | 0.01 | 10.0 | `sphere_cosmic_purple.mat` |
| `projectile2/pet/enraged_volatile_explode.pet` | PointEmitter | AlphaBlendNoGI | cyan | 0.65 | 0.01 | 200.0 | `purple_power.mat` |
| `projectile2/pet/enraged_volatile_explode.pet` | SphereSurfaceEmitter | AlphaTest | cyan | 1.0 | 0.05 | 698.322 | `sparks.mat` |
| `projectile2/pet/enraged_volatile_explode.pet` | PointEmitter | AdditiveBlend | cyan | 0.05 | 0.3 | 53.0425 | `lightning_sphere02.mat` |
| `projectile2/pet/enraged_volatile_explode.pet` | PointEmitter | AlphaTest | cyan | 0.1 | 0.5 | 10.0 | `lightning_ring.mat` |
| `projectile2/pet/enraged_volatile_explode.pet` | PointEmitter | AlphaBlend | cyan | 0.6 | 0.05 | 93.6416 | `scream.mat` |
| `projectile2/pet/enraged_volatile_idle.pet` | PointEmitter | AlphaTest | cyan | 2.0∞ | 1.0 | 7.51092 | `nuke_Base_purple.mat` |
| `projectile2/pet/enraged_volatile_idle.pet` | SphereSurfaceEmitter | AlphaTestNoGI | cyan | 1.5∞ | 1.0 | 20.5868 | `sparks.mat` |
| `projectile2/pet/enraged_volatile_idle.pet` | PointEmitter | AlphaBlend | cyan | 1.0∞ | 0.7 | 8.29694 | `cloud_enrage.mat` |
| `projectile2/pet/enraged_volatile_idle.pet` | PointEmitter | AdditiveBlend | cyan | 2.0∞ | 0.01 | 1.22271 | `sphere_cosmic_purple.mat` |
| `projectile2/pet/enraged_volatile_idle.pet` | PointEmitter | AdditiveBlend | cyan | 0.12∞ | 2.0 | 10.3057 | `lightning_sphere02.mat` |
| `projectile2/pet/enraged_volatile_idle.pet` | PointEmitter | AlphaTest | cyan | 0.1∞ | 1.0 | 10.0 | `lightning_ring.mat` |
| `projectile2/pet/enraged_volatile_idle.pet` | PointEmitter | AdditiveBlend | cyan | 0.12∞ | 2.0 | 10.3057 | `lightning_sphere02.mat` |
| `projectile2/pet/impact_midline.pet` | PointEmitter | AlphaBlend | cyan | 0.15 | 0.01 | 10.0 | `zoom_distort_2.mat` |
| `projectile2/pet/impact_midline.pet` | PointEmitter | AlphaBlend | cyan | 0.2 | 0.01 | 10.0 | `caustics_weak.mat` |
| `projectile2/pet/impact_midline.pet` | PointEmitter | AlphaTest | cyan | 0.3 | 0.01 | 1.91591 | `blue_grad_core.mat` |
| `projectile2/pet/impact_midline.pet` | PointEmitter | AdditiveBlend | cyan | 1.0 | 0.01 | 10.0 | `sphere_cosmic.mat` |
| `projectile2/pet/impact_midline.pet` | PointEmitter | AlphaBlend | cyan | 0.65 | 0.01 | 3.6 | `influence_blueringwave.mat` |
| `projectile2/pet/impact_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.15 | 0.01 | 10.0 | `dark_light_grad.mat` |
| `projectile2/pet/impact_midline.pet` | PointEmitter | Multiplicitive | cyan | 0.35 | 0.01 | 500.0 | `big_proj_tip.mat` |
| `projectile2/pet/impact_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.05 | 0.5 | 53.0425 | `lightning_sphere02.mat` |
| `projectile2/pet/impact_midline.pet` | SphereSurfaceEmitter | AlphaTest | cyan | 1.6 | 0.05 | 1080.54 | `sparks.mat` |
| `projectile2/pet/impact_midline.pet` | PointEmitter | AlphaBlend | cyan | 0.6 | 0.05 | 93.6416 | `scream.mat` |
| `projectile2/pet/impact_midline.pet` | PointEmitter | AdditiveBlend | cyan | 1.5 | 0.01 | 21.9227 | `air_shockwave.mat` |
| `projectile2/pet/impact_midline.pet` | PointEmitter | AlphaBlend | cyan | 1.0 | 0.01 | 10.0 | `waterdropcircledistortion2.mat` |
| `projectile2/pet/impact_midline.pet` | PointEmitter | AdditiveBlend | cyan | 1.0 | 0.01 | 847.162 | `impact_up.mat` |
| `projectile2/pet/projectile_midline.pet` | PointEmitter | Multiplicitive | cyan | 0.75∞ | 0.01 | 10.5594 | `big_proj_tip.mat` |
| `projectile2/pet/projectile_midline.pet` | PointEmitter | AlphaTest | cyan | 0.4∞ | 0.01 | 4.26573 | `blue_grad_core.mat` |
| `projectile2/pet/projectile_midline.pet` | PointEmitter | AlphaTest | cyan | 0.5∞ | 0.01 | 2.48322 | `black_core.mat` |
| `projectile2/pet/projectile_midline.pet` | PointEmitter | AlphaBlend | cyan | 1.0∞ | 1.0 | 3.42282 | `big_proj_ring.mat` |
| `projectile2/pet/projectile_midline.pet` | PointEmitter | AdditiveBlend | cyan | 1.0∞ | 0.01 | 2.41611 | `sphere_cosmic.mat` |
| `projectile2/pet/projectile_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.8∞ | 1.0 | 2.78261 | `RING_Blue.mat` |
| `projectile2/pet/projectile_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.6∞ | 0.01 | 7.77293 | `ring_rays.mat` |
| `projectile2/pet/projectile_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.12∞ | 2.0 | 10.3057 | `lightning_sphere02.mat` |
| `projectile2/pet/projectile_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.5∞ | 2.0 | 6.37555 | `LT_loop01_7x7.mat` |
| `projectile2/pet/projectile_midline.pet` | PointEmitter | AlphaTest | cyan | 1.0∞ | 2.0 | 13.8989 | `plasma_orb.mat` |
| `projectile2/pet/projectile_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.15∞ | 2.0 | 10.6087 | `flare02.mat` |
| `projectile2/pet/projectile_midline.pet` | PointEmitter | AlphaBlend | cyan | 0.15∞ | 1.0 | 10.3057 | `shim_radial.mat` |
| `projectile2/pet/spellcast_top.pet` | PointEmitter | AlphaBlend | cyan | 0.3 | 1.0 | 34.9345 | `cloud_core.mat` |
| `projectile2/pet/spellcast_top.pet` | PointEmitter | AdditiveBlend | cyan | 0.3 | 1.0 | 7.68559 | `sphere_cosmic.mat` |
| `projectile2/pet/spellcast_top.pet` | SphereSurfaceEmitter | AlphaTestNoGI | cyan | 1.5 | 1.0 | 20.5868 | `sparks.mat` |
| `projectile2/pet/spellcast_top.pet` | PointEmitter | AlphaBlendNoGI | cyan | 0.5 | 1.0 | 3.93013 | `chaos_power.mat` |
| `projectile2/pet/volatile_explode.pet` | PointEmitter | AlphaBlend | cyan | 0.65 | 0.01 | 3.6 | `influence_ringwave_yellow.mat` |
| `projectile2/pet/volatile_explode.pet` | PointEmitter | AlphaTest | cyan | 0.1 | 0.01 | 1.91591 | `open_grad_core.mat` |
| `projectile2/pet/volatile_explode.pet` | PointEmitter | AlphaBlend | cyan | 0.15 | 0.01 | 10.0 | `zoom_distort_2.mat` |
| `projectile2/pet/volatile_explode.pet` | PointEmitter | AdditiveBlend | cyan | 0.3 | 0.01 | 10.0 | `sphere_cosmic.mat` |
| `projectile2/pet/volatile_explode.pet` | PointEmitter | AlphaBlendNoGI | cyan | 1.0 | 0.01 | 200.0 | `chaos_power.mat` |
| `projectile2/pet/volatile_explode.pet` | SphereSurfaceEmitter | AlphaTest | cyan | 1.0 | 0.05 | 698.322 | `sparks.mat` |
| `projectile2/pet/volatile_idle.pet` | PointEmitter | AlphaTest | cyan | 2.0∞ | 1.0 | 7.51092 | `nuke_Base_add.mat` |
| `projectile2/pet/volatile_idle.pet` | SphereSurfaceEmitter | AlphaTestNoGI | cyan | 1.5∞ | 1.0 | 20.5868 | `sparks.mat` |
| `projectile2/pet/volatile_idle.pet` | PointEmitter | AlphaBlend | cyan | 1.0∞ | 0.7 | 8.29694 | `cloud_noise02.mat` |
| `projectile2/pet/volatile_idle.pet` | PointEmitter | AdditiveBlend | cyan | 2.0∞ | 0.01 | 1.22271 | `sphere_cosmic.mat` |
| `projectiles/pet/impact_midline.pet` | PointEmitter | AlphaBlend | cyan | 0.15 | 0.01 | 10.0 | `zoom_distort_2.mat` |
| `projectiles/pet/impact_midline.pet` | PointEmitter | AlphaBlend | cyan | 0.2 | 0.01 | 10.0 | `warp_cirlce_3d.mat` |
| `projectiles/pet/impact_midline.pet` | PointEmitter | AlphaTest | cyan | 0.15 | 0.01 | 1.91591 | `open_grad_core.mat` |
| `projectiles/pet/impact_midline.pet` | SphereSurfaceEmitter | AlphaTest | cyan | 0.6 | 0.05 | 274.45 | `sparks.mat` |
| `projectiles/pet/impact_midline.pet` | SphereSurfaceEmitter | AlphaTest | cyan | 0.6 | 0.05 | 698.322 | `sparks.mat` |
| `projectiles/pet/impact_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.3 | 0.01 | 10.0 | `sphere_cosmic.mat` |
| `projectiles/pet/impact_midline.pet` | PointEmitter | AlphaBlend | cyan | 0.3 | 0.01 | 3.42282 | `splash.mat` |
| `projectiles/pet/impact_midline.pet` | PointEmitter | AlphaTest | cyan | 0.6 | 0.05 | 128.077 | `sparks.mat` |
| `projectiles/pet/impact_midline.pet` | PointEmitter | AlphaBlend | cyan | 0.65 | 0.01 | 3.6 | `influence_ringwave_yellow.mat` |
| `projectiles/pet/projectile_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.75∞ | 0.01 | 10.5594 | `proj_tip.mat` |
| `projectiles/pet/projectile_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.5∞ | 0.01 | 9.73154 | `open_grad_core.mat` |
| `projectiles/pet/projectile_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.75∞ | 0.01 | 4.1048 | `proj_tip_shimmer.mat` |
| `rectangle_beam/pet/beam_aftermath.pet` | LineEmitter | AlphaTestNoGI | cyan | 3.0 | 0.01 | 3500.0 | `sparkling.mat` |
| `rectangle_beam/pet/once_fire.pet` | PointEmitter | AlphaTest | cyan | 0.32 | 0.01 | 10.0 | `core_beamage.mat` |
| `rectangle_beam/pet/once_fire.pet` | PointEmitter | Addablend | cyan | 0.4 | 0.01 | 500.0 | `wide_spray.mat` |
| `rectangle_beam/pet/once_fire.pet` | PointEmitter | AdditiveBlend | cyan | 0.35 | 0.01 | 1000.0 | `pulses.mat` |
| `rectangle_beam/pet/once_fire.pet` | PointEmitter | AlphaBlend | cyan | 0.3 | 0.01 | 10.0 | `warp_cirlce_3d.mat` |
| `rectangle_beam/pet/once_fire.pet` | PointEmitter | AlphaBlend | cyan | 0.2 | 0.01 | 10.0 | `zoom_distort_2.mat` |
| `rectangle_beam/pet/once_fire.pet` | PointEmitter | AdditiveBlend | cyan | 0.3 | 0.01 | 276.846 | `firebeam.mat` |
| `rectangle_beam/pet/once_fire.pet` | PointEmitter | AlphaBlend | cyan | 0.4 | 0.01 | 276.846 | `firebeam.mat` |
| `rectangle_beam/pet/once_fire.pet` | PointEmitter | AlphaBlend | cyan | 0.5 | 0.05 | 26.2238 | `scream.mat` |
| `rectangle_beam/pet/once_fire.pet` | SphereEmitter | AdditiveBlend | cyan | 0.5 | 0.01 | 500.0 | `lens_flare.mat` |
| `rectangle_beam/pet/once_fire.pet` | PointEmitter | AdditiveBlend | cyan | 0.4 | 0.01 | 1.87919 | `core_beam.mat` |
| `rectangle_beam/pet/once_fire_01.pet` | PointEmitter | AlphaTest | cyan | 0.5 | 0.01 | 10.0 | `core_beamage.mat` |
| `rectangle_beam/pet/once_fire_01.pet` | PointEmitter | Addablend | cyan | 0.25 | 0.01 | 500.0 | `wide_spray.mat` |
| `rectangle_beam/pet/once_fire_01.pet` | PointEmitter | AlphaBlend | cyan | 0.15 | 0.01 | 10.0 | `warp_cirlce_3d.mat` |
| `rectangle_beam/pet/once_fire_01.pet` | PointEmitter | AlphaBlend | cyan | 0.2 | 0.01 | 10.0 | `zoom_distort_2.mat` |
| `rectangle_beam/pet/once_fire_01.pet` | PointEmitter | AdditiveBlend | cyan | 0.5 | 0.01 | 276.846 | `firebeam.mat` |
| `rectangle_beam/pet/once_fire_01.pet` | PointEmitter | Multiplicitive | cyan | 0.35 | 0.01 | 276.846 | `firebeam.mat` |
| `rectangle_beam/pet/once_fire_01.pet` | PointEmitter | AlphaBlend | cyan | 0.5 | 0.05 | 26.2238 | `scream.mat` |
| `rectangle_beam/pet/once_fire_01.pet` | SphereEmitter | AdditiveBlend | cyan | 0.35 | 0.01 | 224.891 | `lens_flare.mat` |
| `rectangle_beam/pet/once_fire_01.pet` | PointEmitter | AdditiveBlend | cyan | 1.0 | 0.01 | 1.87919 | `core_beam.mat` |
| `rectangle_beam/pet/once_fire_01.pet` | PointEmitter | AlphaBlend | cyan | 0.2 | 0.01 | 10.0 | `beam_new.mat` |
| `rectangle_beam/pet/once_fire_01.pet` | PointEmitter | AdditiveBlend | cyan | 0.5 | 0.01 | 319.089 | `BU_beam_sml_01.mat` |
| `rectangle_beam/pet/once_fire_01.pet` | PointEmitter | AdditiveBlend | cyan | 1.0 | 0.08 | 20.0 | `air_shockwave.mat` |
| `rectangle_beam/pet/once_fire_01.pet` | PointEmitter | AlphaTestNoGI | cyan | 1.0 | 0.01 | 3500.0 | `sparkling.mat` |
| `rectangle_beam/pet/once_fire_01.pet` | PointEmitter | AdditiveBlend | cyan | 0.35 | 0.01 | 10.0 | `blue_lens_flare.mat` |
| `rectangle_beam/pet/once_fire_01.pet` | PointEmitter | AdditiveBlend | cyan | 1.0 | 0.08 | 20.0 | `air_shockwave.mat` |
| `rectangle_beam/pet/once_fire_01.pet` | PointEmitter | AdditiveBlend | cyan | 1.0 | 0.08 | 20.0 | `air_shockwave.mat` |
| `rectangle_beam/pet/once_fire_01.pet` | PointEmitter | AlphaBlend | cyan | 0.5 | 0.05 | 26.2238 | `scream.mat` |
| `rectangle_beam/pet/once_fire_box.pet` | AxisAlignedBoxEmitter | AlphaTestNoGI | cyan | 1.0 | 0.08 | 513.035 | `sparkling.mat` |
| `rectangle_beam/pet/once_fire_box.pet` | AxisAlignedBoxEmitter | AlphaBlend | cyan | 0.5 | 0.01 | 3000.0 | `poison_shimmer.mat` |
| `rectangle_beam/pet/once_start_bu.pet` | PointEmitter | AlphaTest | cyan | 1.0 | 0.01 | 319.089 | `BU_beam_sml.mat` |
| `rectangle_beam/pet/once_start_bu.pet` | PointEmitter | Multiplicitive | cyan | 0.8 | 0.1 | 33.8959 | `proj_tip.mat` |
| `rectangle_beam/pet/once_start_bu.pet` | PointEmitter | AlphaTest | cyan | 1.0 | 0.01 | 12.0134 | `open_grad_core.mat` |
| `rectangle_beam/pet/once_start_bu.pet` | PointEmitter | AlphaTest | cyan | 1.0 | 0.01 | 12.0134 | `black_sphere.mat` |
| `rectangle_beam/pet/once_start_bu.pet` | PointEmitter | AlphaTest | cyan | 0.5 | 0.6 | 20.0 | `wind_02.mat` |
| `rectangle_beam/pet/once_start_bu.pet` | PointEmitter | AdditiveBlend | cyan | 0.3 | 1.0 | 11.6661 | `lens_flare.mat` |
| `rectangle_beam/pet/once_start_bu_01.pet` | PointEmitter | AlphaBlend | cyan | 1.3 | 0.01 | 319.089 | `BU_beam_sml_02.mat` |
| `rectangle_beam/pet/once_start_bu_01.pet` | PointEmitter | Multiplicitive | cyan | 1.2 | 0.1 | 33.8959 | `proj_tip.mat` |
| `rectangle_beam/pet/once_start_bu_01.pet` | PointEmitter | AlphaTest | cyan | 1.0 | 0.01 | 12.0134 | `open_grad_core.mat` |
| `rectangle_beam/pet/once_start_bu_01.pet` | PointEmitter | AlphaBlend | cyan | 0.6 | 1.0 | 21.5692 | `suck01_8x8.mat` |
| `rectangle_beam/pet/once_start_bu_01.pet` | PointEmitter | AdditiveBlend | cyan | 0.3 | 0.7 | 11.3537 | `blue_lens_flare_fire.mat` |
| `rectangle_beam/pet/once_start_bu_01.pet` | PointEmitter | AlphaBlend | cyan | 0.512 | 0.7 | 20.0 | `cloud_noise02.mat` |
| `rectangle_beam/pet/once_start_bu_01.pet` | LineEmitter | AlphaBlend | cyan | 0.306 | 0.8 | 12.6638 | `black_trail.mat` |
| `rectangle_beam/pet/once_start_sphere.pet` | SphereEmitter | AlphaTestNoGI | cyan | 1.0 | 0.35 | 193.886 | `sparkling.mat` |
| `rectangle_beam2/pet/once_fire_01.pet` | PointEmitter | AlphaTest | cyan | 0.35 | 0.01 | 500.0 | `wide_spray.mat` |
| `rectangle_beam2/pet/once_fire_01.pet` | PointEmitter | AlphaBlend | cyan | 0.2 | 0.01 | 10.0 | `zoom_distort_2.mat` |
| `rectangle_beam2/pet/once_fire_01.pet` | PointEmitter | AlphaTest | cyan | 0.85 | 0.01 | 140.823 | `firebeam.mat` |
| `rectangle_beam2/pet/once_fire_01.pet` | PointEmitter | AlphaBlend | cyan | 0.5 | 0.05 | 26.2238 | `scream.mat` |
| `rectangle_beam2/pet/once_fire_01.pet` | PointEmitter | AdditiveBlend | cyan | 0.4 | 0.1 | 24.904 | `lens_flare.mat` |
| `rectangle_beam2/pet/once_fire_01.pet` | PointEmitter | AdditiveBlend | cyan | 0.6 | 0.01 | 1.87919 | `core_beam.mat` |
| `rectangle_beam2/pet/once_fire_01.pet` | PointEmitter | AdditiveBlend | cyan | 0.5 | 0.01 | 319.089 | `BU_beam_sml_01.mat` |
| `rectangle_beam2/pet/once_fire_01.pet` | PointEmitter | AlphaBlend | cyan | 0.5 | 0.05 | 26.2238 | `scream.mat` |
| `rectangle_beam2/pet/once_fire_01.pet` | PointEmitter | AlphaBlend | cyan | 0.3 | 0.01 | 10.0 | `warp_cirlce_3d.mat` |
| `rectangle_beam2/pet/once_fire_01.pet` | PointEmitter | AlphaTest | cyan | 3.0 | 0.01 | 40000.0 | `sparks.mat` |
| `rectangle_beam2/pet/once_fire_01.pet` | PointEmitter | AlphaTest | cyan | 0.65 | 0.01 | 124.161 | `lightning.mat` |
| `rectangle_beam2/pet/once_fire_01.pet` | PointEmitter | AlphaTest | cyan | 0.75 | 0.01 | 124.161 | `lightning2.mat` |
| `rectangle_beam2/pet/once_fire_01.pet` | LineEmitter | AlphaTest | cyan | 3.0 | 0.2 | 726.455 | `sparks.mat` |
| `rectangle_beam2/pet/once_fire_01.pet` | PointEmitter | AdditiveBlend | cyan | 0.3 | 0.1 | 6.1745 | `shimmer_Vlines.mat` |
| `rectangle_beam2/pet/once_fire_01.pet` | LineEmitter | AlphaBlend | cyan | 6.0 | 0.01 | 1510.07 | `burnt_grd.mat` |
| `rectangle_beam2/pet/once_start_bu_01.pet` | PointEmitter | Multiplicitive | cyan | 1.7 | 0.1 | 33.8959 | `proj_tip.mat` |
| `rectangle_beam2/pet/once_start_bu_01.pet` | PointEmitter | AlphaTest | cyan | 1.7 | 0.01 | 12.0134 | `open_grad_core.mat` |
| `rectangle_beam2/pet/once_start_bu_01.pet` | PointEmitter | AlphaBlend | cyan | 0.6 | 1.0 | 19.2537 | `suck01_8x8.mat` |
| `rectangle_beam2/pet/once_start_bu_01.pet` | PointEmitter | AlphaBlend | cyan | 0.3 | 1.6 | 11.0738 | `charging_core.mat` |
| `rectangle_beam2/pet/once_start_bu_01.pet` | PointEmitter | AlphaBlend | cyan | 0.512 | 1.5 | 20.0 | `cloud_noise02.mat` |
| `rectangle_beam2/pet/once_start_bu_01.pet` | PointEmitter | AlphaBlend | cyan | 0.6 | 0.9 | 12.6638 | `black_trail.mat` |
| `rectangle_beam2/pet/once_start_bu_01.pet` | PointEmitter | AlphaBlend | cyan | 0.2 | 1.6 | 10.0 | `zoom_distort_2.mat` |
| `rectangle_beam2/pet/once_start_bu_01.pet` | PointEmitter | AlphaBlend | cyan | 0.3 | 1.6 | 7.11409 | `warp_cirlce_3d.mat` |
| `rectangle_beam2/pet/suck_in.pet` | PointEmitter | AlphaBlend | cyan | 0.3 | 0.01 | 10.0 | `zoom_distort_2.mat` |
| `rectangle_beam2/pet/suck_in.pet` | PointEmitter | AlphaBlend | cyan | 0.4 | 0.01 | 10.0 | `warp_cirlce_3d.mat` |
| `rectangle_beam2/pet/suck_in.pet` | PointEmitter | AdditiveBlend | cyan | 0.3 | 0.01 | 143.232 | `shockwave_sphere.mat` |
| `revive_maven/pet/frameupper.pet` | LineEmitter | AdditiveBlend | cyan | 1.0∞ | 0.8 | 14.2763 | `sphere_cosmic.mat` |
| `revive_maven/pet/frameupper.pet` | PointEmitter | AlphaBlend | cyan | 0.3∞ | 0.8 | 4.63087 | `zoom_distort_2.mat` |
| `revive_maven/pet/frameupper.pet` | LineEmitter | AlphaBlend | cyan | 2.0∞ | 0.8 | 7.04698 | `sand1_prtcls.mat` |
| `void_zone/pet/fadein_mid.pet` | PointEmitter | AlphaBlend | cyan | 0.1 | 1.0 | 59.6592 | `black_hole_field.mat` |
| `void_zone/pet/fadein_mid.pet` | PointEmitter | AdditiveBlend | cyan | 1.0 | 0.01 | 500.0 | `influence_ringwave.mat` |
| `void_zone/pet/fadein_mid.pet` | PointEmitter | AlphaBlend | cyan | 1.0 | 0.5 | 8.99563 | `wave_grd.mat` |
| `void_zone/pet/frameupper.pet` | LineEmitter | Multiplicitive | cyan | 1.0∞ | 1.0 | 20.0 | `dark_wisps.mat` |
| `void_zone/pet/frameupper.pet` | LineEmitter | AdditiveBlend | cyan | 2.0∞ | 0.3 | 12.1739 | `treasure_bits_at.mat` |
| `void_zone/pet/idle_circle.pet` | CircleEmitter | AdditiveBlend | cyan | 1.0∞ | 0.28 | 13.9738 | `star_twinkle_notasgold.mat` |
| `void_zone/pet/idle_mid.pet` | PointEmitter | AlphaBlend | cyan | 1.0∞ | 0.01 | 8.99563 | `wave_grd.mat` |
| `void_zone/pet/ripple_aura_circle.pet` | CircleEmitter | AdditiveBlend | cyan | 2.0∞ | 0.3 | 12.1739 | `treasure_bits_at.mat` |
| `void_zone/pet/ripple_aura_circle.pet` | CircleEmitter | AdditiveBlend | cyan | 1.0∞ | 0.28 | 40.0 | `star_twinkle_notasgold.mat` |
| `void_zone/pet/ripple_aura_cyl.pet` | CylinderEmitter | Multiplicitive | cyan | 1.0∞ | 1.0 | 20.0 | `dark_wisps.mat` |
| `void_zone/pet/ripple_aura_cyl.pet` | CylinderEmitter | AdditiveBlend | cyan | 1.0∞ | 0.28 | 17.2926 | `star_twinkle_notasgold.mat` |
| `void_zone/pet/ripple_aura_ptemit.pet` | PointEmitter | AlphaTest | cyan | 1.0∞ | 1.0 | 4.80349 | `space_02.mat` |
| `void_zone/pet/ripple_aura_ptemit.pet` | PointEmitter | AlphaBlend | cyan | 1.0∞ | 0.01 | 8.99563 | `wave_grd.mat` |
| `void_zone/pet/ripple_aura_ptemit.pet` | PointEmitter | AlphaBlend | cyan | 1.0∞ | 1.0 | 1.39738 | `waterdropcircledistortion2.mat` |

#### `bubble_bosses/` — Memory-bubble bosses ("bubble" phase)

#### `buffs/` — Buffs / orb buffs placed on the arena

| Rig (`.ao`) | default anim | animation events (time → particle) | referenced by |
|---|---|---|---|
| `accelerating_volatiles/explode.ao` | `explode_01` | explode_01: 0.00s speed_zone_explode.pet  ♪ explode_01: Impact | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `accelerating_volatiles/speed_zone.ao` | `loop` | loop: 0.00s speed_zone.pet; 0.00s speed_zone_circle.pet  ♪ loop: Idle.loop.ogg | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `barrier_orbs/barrier.ao` | `barrier` | barrier: 0.00s barrier_buff_orb.pet  ♪ barrier: BarrierProj.loop.ogg | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `barrier_orbs/barrier_beam.ao` | `beam` | beam: 0.00s barrier_beam.pet  ♪ beam: Beam.loop.ogg | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `barrier_orbs/beam_start.ao` | `animate` | _no particle events_  ♪ animate: Appear, Appear, Appear, Appear | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `beam_orbs/beam.ao` | `once` | once: 0.00s laser_beam.pet; 0.00s laser_end.pet; 0.00s laser_end.pet  ♪ once: Beam | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `buffing_orbs/buff_orbs.ao` | `idle` | death: 0.00s buff_orb_death.pet / emerge: 0.00s buff_orb_fade_core.pet; 0.35s buff_orb_idle_core.pet / explode: 0.00s buff_orb_explode.pet / flinch: 0.00s buff_orb_idle_core.pet; 0.00s buff_orb_flinch.pet / idle: 0.00s buff_orb_idle_core.pet / move: 0.00s buff_orb_idle_core.pet / spellcast_01: 0.00s buff_orb_spellcast.pet; 0.00s buff_orb_idle_core_spellcast.pet  ♪ death: Death / emerge: Emerge / explode: Explode / flinch: Idle.loop.ogg, Flinch / idle: Idle.loop.ogg / move: Idle.loop.ogg / spellcast_01: Idle.loop.ogg, DamageBeam, DamageBeam, DamageBeam, DamageBeam | `thecollectormaporb.act [act animated_object]` |
| `chasing_void/debuff_void.ao` | `debuff_aura` | debuff_aura: 0.00s aura_circle.pet; 0.00s aura_center.pet  ♪ debuff_aura: Debuff.loop.ogg | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `chilled_grd/chilled_grd.ao` | `fadein` | fadein: 0.06s ground_mist.pet / loop: 0.06s ground_mist.pet  ♪ fadein: Start / loop: Ice.loop.ogg | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `cosmic_double/epks/fadeinaudio.ao` | `animate` | _no particle events_  ♪ animate: Start | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `cosmic_double/epks/fadeoutaudio.ao` | `animate` | _no particle events_  ♪ animate: End | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `cosmic_wall/cosmic_wall.ao` | `loop` | loop: 0.00s wall_sparkles.pet; 0.00s crystal_wall.pet; 0.00s wall_bottom.pet; 0.00s wall_bottom.pet  ♪ loop: Wall.loop.ogg | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `guard_skill/guard_beam.ao` | `once` | once: 0.00s once_start_end.pet; 0.00s once_end_start.pet  ♪ once: GuardBeam | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `guard_skill/guarding.ao` | `animate` | animate: 0.00s guarding_fx.pet  ♪ animate: Guarding | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `heal/beam/heal_beam.ao` | `once` | once: 0.00s once_start_end.pet; 0.00s once_end_start.pet  ♪ once: Heal | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `infused_weapons/power_up_beam.ao` | `once` | once: 0.00s once_start_end.pet; 0.00s once_end_start.pet  ♪ once: BuffBeam | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `space_vines/aoe_grd.ao` | `once` | once: 0.00s midline.pet; 0.50s active_midline.pet  ♪ once: Horror, Marker | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `space_vines/entrap_beam.ao` | `attach` | _no particle events_  ♪ attach: SmallVineStart / detach_01: SmallVineEnd / detach_02: SmallVineEnd / detach_03: SmallVineEnd / detach_04: SmallVineEnd / loop: SmallVine.loop.ogg | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `star_charges/maven_charge.ao` | `orb_idle` | orb_idle: 0.00s maven_charge.pet  ♪ orb_finish: Finish / orb_idle: Appear.once.ogg, Loop.loop.ogg | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |

| Particle (`.pet`) | emitter | blend | colour | life | emit | pps | texture |
|---|---|---|---|---|---|---|---|
| `accelerating_volatiles/fx/speed_zone.pet` | PointEmitter | AlphaBlend | cyan | 0.05∞ | 1.0 | 220.879 | `caustics.mat` |
| `accelerating_volatiles/fx/speed_zone.pet` | PointEmitter | AdditiveBlend | cyan | 2.0∞ | 0.5 | 2.76409 | `sphere_cosmic.mat` |
| `accelerating_volatiles/fx/speed_zone_buff.pet` | PointEmitter | AdditiveBlend | cyan | 0.25∞ | 1.0 | 32.9264 | `sharp.mat` |
| `accelerating_volatiles/fx/speed_zone_circle.pet` | CircleEmitter | AdditiveBlend | cyan | 0.2∞ | 1.0 | 240.651 | `sparkles.mat` |
| `accelerating_volatiles/fx/speed_zone_circle.pet` | CircleEmitter | Addablend | cyan | 0.225∞ | 0.01 | 74.7391 | `bolt_blast.mat` |
| `accelerating_volatiles/fx/speed_zone_explode.pet` | PointEmitter | AlphaBlend | cyan | 1.0 | 0.01 | 10.0 | `caustics.mat` |
| `accelerating_volatiles/fx/speed_zone_explode.pet` | PointEmitter | AdditiveBlend | cyan | 0.135 | 0.01 | 234.774 | `sparkles.mat` |
| `accelerating_volatiles/fx/speed_zone_explode.pet` | PointEmitter | AdditiveBlend | cyan | 0.35 | 0.01 | 1.14092 | `sphere_cosmic.mat` |
| `accelerating_volatiles/fx/speed_zone_explode.pet` | PointEmitter | AdditiveBlend | cyan | 0.4 | 0.01 | 12.5334 | `electro_add.mat` |
| `accelerating_volatiles/fx/speed_zone_explode.pet` | SphereSurfaceEmitter | AlphaTestNoGI | cyan | 2.0 | 0.05 | 1108.07 | `sparkling.mat` |
| `accelerating_volatiles/fx/speed_zone_explode.pet` | PointEmitter | AlphaBlend | cyan | 1.25 | 0.01 | 491.281 | `black_ringfire_multi.mat` |
| `accelerating_volatiles/fx/speed_zone_explode.pet` | PointEmitter | Addablend | cyan | 0.15 | 0.05 | 280.541 | `bolt_blast.mat` |
| `barrier_orbs/fx/barrier_beam.pet` | PointEmitter | AdditiveBlend | cyan | 1.0∞ | 1.0 | 3.70382 | `barrier_beam.mat` |
| `barrier_orbs/fx/barrier_beam.pet` | PointEmitter | AdditiveBlend | cyan | 1.0∞ | 1.0 | 3.70382 | `barrier_beam_shimmer.mat` |
| `barrier_orbs/fx/barrier_buff_orb.pet` | PointEmitter | AdditiveBlend | cyan | 1.0∞ | 1.0 | 3.10581 | `barrier_buff.mat` |
| `barrier_orbs/fx/barrier_buff_orb.pet` | PointEmitter | AlphaBlend | cyan | 1.0∞ | 1.0 | 3.10581 | `barrier_buff_shimmer.mat` |
| `beam_orbs/pet/laser_beam.pet` | LineEmitter | AdditiveBlend | cyan | 0.412 | 0.1 | 138.397 | `fire_bits_2X2.mat` |
| `beam_orbs/pet/laser_beam.pet` | PointEmitter | AlphaBlend | cyan | 0.15 | 0.01 | 6.06936 | `zoom_distort_2.mat` |
| `beam_orbs/pet/laser_beam.pet` | PointEmitter | AlphaTest | cyan | 0.3 | 0.5 | 24.0376 | `energydots_core.mat` |
| `beam_orbs/pet/laser_end.pet` | PointEmitter | AlphaBlend | cyan | 0.458 | 0.5 | 11.6014 | `space_floor.mat` |
| `beam_orbs/pet/laser_end.pet` | PointEmitter | AlphaBlend | cyan | 0.412 | 0.5 | 65.2477 | `fire_bits_2X2.mat` |
| `beam_orbs/pet/laser_end.pet` | PointEmitter | AdditiveBlend | cyan | 0.3 | 0.5 | 7.98658 | `lens_flare.mat` |
| `buffing_orbs/fx/buff_orb_death.pet` | PointEmitter | AlphaBlend | cyan | 1.5 | 0.01 | 10.0 | `orb_rings.mat` |
| `buffing_orbs/fx/buff_orb_death.pet` | PointEmitter | AlphaBlend | cyan | 1.5 | 0.01 | 10.0 | `orb_rings.mat` |
| `buffing_orbs/fx/buff_orb_death.pet` | PointEmitter | AlphaBlend | cyan | 1.5 | 0.01 | 10.0 | `orb_rings.mat` |
| `buffing_orbs/fx/buff_orb_death.pet` | PointEmitter | AlphaBlend | cyan | 1.5 | 0.01 | 10.0 | `orb_rings.mat` |
| `buffing_orbs/fx/buff_orb_death.pet` | PointEmitter | AlphaBlend | cyan | 1.5 | 0.01 | 10.0 | `orb_rings.mat` |
| `buffing_orbs/fx/buff_orb_death.pet` | PointEmitter | AlphaBlend | cyan | 2.0 | 0.01 | 10.0 | `orb_rings.mat` |
| `buffing_orbs/fx/buff_orb_death.pet` | PointEmitter | AlphaBlend | cyan | 2.0 | 0.01 | 10.0 | `orb_rings.mat` |
| `buffing_orbs/fx/buff_orb_death.pet` | PointEmitter | AlphaBlend | cyan | 2.0 | 0.01 | 10.0 | `orb_rings.mat` |
| `buffing_orbs/fx/buff_orb_death.pet` | PointEmitter | AlphaBlend | cyan | 2.0 | 0.01 | 10.0 | `orb_rings.mat` |
| `buffing_orbs/fx/buff_orb_death.pet` | PointEmitter | AlphaBlend | cyan | 2.0 | 0.01 | 10.0 | `orb_rings.mat` |
| `buffing_orbs/fx/buff_orb_death.pet` | PointEmitter | AlphaBlend | cyan | 0.5 | 0.01 | 10.0 | `caustics.mat` |
| `buffing_orbs/fx/buff_orb_death.pet` | SphereSurfaceEmitter | Addablend | cyan | 0.5 | 0.25 | 66.2906 | `bolt_blast.mat` |
| `buffing_orbs/fx/buff_orb_death.pet` | LineEmitter | AlphaBlend | cyan | 2.0 | 0.2 | 676.912 | `sand1_prtcls.mat` |
| `buffing_orbs/fx/buff_orb_death.pet` | PointEmitter | AdditiveBlend | cyan | 0.6 | 0.01 | 354.046 | `sphere_cosmic.mat` |
| `buffing_orbs/fx/buff_orb_explode.pet` | CircleEmitter | AlphaBlend | cyan | 2.0 | 0.01 | 10.0 | `orb_rings_explode.mat` |
| `buffing_orbs/fx/buff_orb_explode.pet` | CircleEmitter | AlphaBlend | cyan | 2.0 | 0.01 | 10.0 | `orb_rings_explode.mat` |
| `buffing_orbs/fx/buff_orb_explode.pet` | CircleEmitter | AlphaBlend | cyan | 2.0 | 0.01 | 10.0 | `orb_rings_explode.mat` |
| `buffing_orbs/fx/buff_orb_explode.pet` | CircleEmitter | AlphaBlend | cyan | 2.0 | 0.01 | 10.0 | `orb_rings_explode.mat` |
| `buffing_orbs/fx/buff_orb_explode.pet` | CircleEmitter | AlphaBlend | cyan | 2.0 | 0.01 | 10.0 | `orb_rings_explode.mat` |
| `buffing_orbs/fx/buff_orb_explode.pet` | CircleEmitter | AlphaBlend | cyan | 2.0 | 0.01 | 10.0 | `orb_rings_explode.mat` |
| `buffing_orbs/fx/buff_orb_explode.pet` | CircleEmitter | AlphaBlend | cyan | 2.0 | 0.01 | 10.0 | `orb_rings_explode.mat` |
| `buffing_orbs/fx/buff_orb_explode.pet` | CircleEmitter | AlphaBlend | cyan | 2.0 | 0.01 | 10.0 | `orb_rings_explode.mat` |
| `buffing_orbs/fx/buff_orb_explode.pet` | CircleEmitter | AlphaBlend | cyan | 2.0 | 0.01 | 10.0 | `orb_rings_explode.mat` |
| `buffing_orbs/fx/buff_orb_explode.pet` | CircleEmitter | AlphaBlend | cyan | 2.0 | 0.01 | 10.0 | `orb_rings_explode.mat` |
| `buffing_orbs/fx/buff_orb_explode.pet` | CircleEmitter | AlphaBlend | cyan | 2.0 | 0.01 | 10.0 | `orb_rings_explode.mat` |
| `buffing_orbs/fx/buff_orb_fade_core.pet` | PointEmitter | AlphaBlend | cyan | 0.5 | 0.01 | 10.0 | `caustics.mat` |
| `buffing_orbs/fx/buff_orb_fade_core.pet` | PointEmitter | Addablend | cyan | 0.15 | 0.5 | 179.715 | `bolt_blast.mat` |
| `buffing_orbs/fx/buff_orb_fade_core.pet` | PointEmitter | AdditiveBlend | cyan | 0.2 | 0.5 | 12.5334 | `electro_add.mat` |
| `buffing_orbs/fx/buff_orb_fade_core.pet` | PointEmitter | AlphaBlend | cyan | 1.0 | 0.5 | 7.04698 | `space_floor.mat` |
| `buffing_orbs/fx/buff_orb_fade_core.pet` | SphereSurfaceEmitter | AdditiveBlend | cyan | 0.3 | 1.0 | 15.2369 | `sparkles.mat` |
| `buffing_orbs/fx/buff_orb_fade_core.pet` | PointEmitter | AdditiveBlend | cyan | 1.0 | 0.5 | 1.14092 | `sphere_cosmic.mat` |
| `buffing_orbs/fx/buff_orb_flinch.pet` | PointEmitter | Addablend | cyan | 0.15 | 0.1 | 179.715 | `bolt_blast.mat` |
| `buffing_orbs/fx/buff_orb_flinch.pet` | PointEmitter | AdditiveBlend | cyan | 0.2 | 0.01 | 12.5334 | `electro_add.mat` |
| `buffing_orbs/fx/buff_orb_idle_core.pet` | PointEmitter | — | cyan | 0.15∞ | 1.0 | 10.0 | `caustics.mat` |
| `buffing_orbs/fx/buff_orb_idle_core.pet` | SphereSurfaceEmitter | — | cyan | 0.2∞ | 0.01 | 6.26961 | `bolt_blast.mat` |
| `buffing_orbs/fx/buff_orb_idle_core.pet` | PointEmitter | — | cyan | 0.2∞ | 1.0 | 12.5334 | `electro_add.mat` |
| `buffing_orbs/fx/buff_orb_idle_core.pet` | PointEmitter | — | cyan | 3.0∞ | 0.01 | 1.16897 | `sphere_cosmic.mat` |
| `buffing_orbs/fx/buff_orb_idle_core.pet` | PointEmitter | — | cyan | 1.0∞ | 1.0 | 7.04698 | `space_floor.mat` |
| `buffing_orbs/fx/buff_orb_idle_core.pet` | SphereSurfaceEmitter | — | cyan | 0.3∞ | 1.0 | 15.2369 | `sparkles.mat` |
| `buffing_orbs/fx/buff_orb_idle_core.pet` | PointEmitter | — | cyan | 3.0∞ | 0.01 | 0.460143 | `sphere_cosmic.mat` |
| `buffing_orbs/fx/buff_orb_idle_core.pet` | PointEmitter | — | cyan | 1.0∞ | 1.0 | 7.04698 | `space_floor.mat` |
| `buffing_orbs/fx/buff_orb_idle_core_spellcast.pet` | PointEmitter | AlphaBlend | cyan | 0.15∞ | 1.0 | 10.0 | `caustics.mat` |
| `buffing_orbs/fx/buff_orb_idle_core_spellcast.pet` | SphereSurfaceEmitter | Addablend | cyan | 0.2∞ | 0.01 | 6.26961 | `bolt_blast.mat` |
| `buffing_orbs/fx/buff_orb_idle_core_spellcast.pet` | PointEmitter | AdditiveBlend | cyan | 0.2∞ | 1.0 | 12.5334 | `electro_add.mat` |
| `buffing_orbs/fx/buff_orb_idle_core_spellcast.pet` | PointEmitter | AdditiveBlend | cyan | 3.0∞ | 0.01 | 1.16897 | `sphere_cosmic.mat` |
| `buffing_orbs/fx/buff_orb_idle_core_spellcast.pet` | PointEmitter | AlphaBlend | cyan | 1.0∞ | 1.0 | 7.04698 | `space_floor.mat` |
| `buffing_orbs/fx/buff_orb_idle_core_spellcast.pet` | SphereSurfaceEmitter | AdditiveBlend | cyan | 0.3∞ | 1.0 | 15.2369 | `sparkles.mat` |
| `buffing_orbs/fx/buff_orb_idle_core_spellcast.pet` | PointEmitter | AdditiveBlend | cyan | 3.0∞ | 0.01 | 0.460143 | `sphere_cosmic.mat` |
| `buffing_orbs/fx/buff_orb_spellcast.pet` | PointEmitter | Addablend | cyan | 0.15 | 0.55 | 179.715 | `bolt_blast.mat` |
| `buffing_orbs/fx/buff_orb_spellcast.pet` | PointEmitter | AdditiveBlend | cyan | 0.2 | 0.55 | 12.5334 | `electro_add.mat` |
| `buffing_orbs/fx/buff_orb_spellcast.pet` | SphereSurfaceEmitter | AdditiveBlend | cyan | 0.3 | 0.6 | 15.2369 | `sparkles.mat` |
| `chasing_void/fx/aura_center.pet` | PointEmitter | AlphaBlend | cyan | 2.0∞ | 1.0 | 3.2154 | `black_ringfire_multi.mat` |
| `chasing_void/fx/aura_circle.pet` | CircleEmitter | — | cyan | 0.2∞ | 0.01 | 141.844 | `bolt_blast.mat` |
| `chasing_void/fx/aura_circle.pet` | CircleEmitter | — | cyan | 0.3∞ | 1.0 | 75.4887 | `sparkles.mat` |
| `chasing_void/fx/aura_circle.pet` | CircleEmitter | — | cyan | 2.0∞ | 1.0 | 15.4931 | `space_floor.mat` |
| `chilled_grd/pet/ground_mist.pet` | CylinderEmitter | AlphaBlend | cyan | 3.0∞ | 0.01 | 10.0 | `Dirt_Charge.mat` |
| `cosmic_wall/fx/crystal_wall.pet` | PointEmitter | AlphaBlend | cyan | 1.0∞ | 1.0 | 3.19124 | `crystal_wall.mat` |
| `cosmic_wall/fx/crystal_wall.pet` | PointEmitter | AlphaBlend | cyan | 1.0∞ | 1.0 | 3.19124 | `crystal_wall_shimmer.mat` |
| `cosmic_wall/fx/wall_bottom.pet` | AxisAlignedBoxEmitter | AdditiveBlend | cyan | 1.0∞ | 1.0 | 28.5945 | `sparkles_grd.mat` |
| `cosmic_wall/fx/wall_grd_sparkles.pet` | AxisAlignedBoxEmitter | AdditiveBlend | cyan | 0.5∞ | 1.0 | 17.5946 | `sparkles.mat` |
| `cosmic_wall/fx/wall_sparkles.pet` | AxisAlignedBoxEmitter | AdditiveBlend | cyan | 0.2∞ | 1.0 | 1.98612 | `sparkles.mat` |
| `guard_skill/pet/guard_beam/once_end_start.pet` | PointEmitter | AlphaBlend | cyan | 0.2 | 0.01 | 10.0 | `zoom_distort_2.mat` |
| `guard_skill/pet/guard_beam/once_end_start.pet` | PointEmitter | AdditiveBlend | cyan | 0.3 | 0.01 | 209.732 | `lens_flare.mat` |
| `guard_skill/pet/guard_beam/once_end_start.pet` | PointEmitter | AlphaTest | cyan | 0.2 | 0.01 | 423.171 | `energy_scroll.mat` |
| `guard_skill/pet/guard_beam/once_end_start.pet` | PointEmitter | AlphaTest | cyan | 0.3 | 0.01 | 2.48322 | `energydots_core.mat` |
| `guard_skill/pet/guard_beam/once_start_end.pet` | PointEmitter | AlphaBlend | cyan | 0.15 | 0.01 | 10.0 | `zoom_distort_2.mat` |
| `guard_skill/pet/guard_beam/once_start_end.pet` | PointEmitter | AdditiveBlend | cyan | 0.3 | 0.01 | 209.732 | `lens_flare.mat` |
| `guard_skill/pet/guard_beam/once_start_end.pet` | PointEmitter | AlphaTest | cyan | 0.3 | 0.01 | 243.289 | `energy_scroll.mat` |
| `guard_skill/pet/guard_beam/once_start_end.pet` | PointEmitter | AlphaTest | cyan | 0.3 | 0.01 | 2.48322 | `energydots_core.mat` |
| `guard_skill/pet/guarding/guarding_fx.pet` | PointEmitter | AlphaBlend | cyan | 0.15 | 0.01 | 119.128 | `shockwave.mat` |
| `guard_skill/pet/guarding/guarding_fx.pet` | PointEmitter | AlphaTestNoGI | cyan | 0.5 | 0.01 | 848.993 | `sparkling.mat` |
| `guard_skill/pet/guarding/guarding_fx.pet` | PointEmitter | AlphaBlend | cyan | 0.2 | 0.01 | 10.0 | `zoom_distort_2.mat` |
| `guard_skill/pet/guarding/guarding_fx.pet` | PointEmitter | AlphaTest | cyan | 0.2 | 0.01 | 423.171 | `energy_scroll.mat` |
| `heal/beam/pet/once_end_start.pet` | PointEmitter | AlphaBlend | cyan | 0.2 | 0.01 | 10.0 | `zoom_distort_2.mat` |
| `heal/beam/pet/once_end_start.pet` | PointEmitter | AdditiveBlend | cyan | 0.3 | 0.01 | 209.732 | `lens_flare.mat` |
| `heal/beam/pet/once_end_start.pet` | PointEmitter | AlphaTest | cyan | 0.2 | 0.01 | 423.171 | `energy_scroll.mat` |
| `heal/beam/pet/once_heal.pet` | LineEmitter | AlphaBlend | cyan | 0.5 | 1.0 | 10.0 | `suckin.mat` |
| `heal/beam/pet/once_heal.pet` | LineEmitter | AlphaTest | cyan | 0.65 | 1.0 | 14.5771 | `cosmic_splash.mat` |
| `heal/beam/pet/once_start_end.pet` | PointEmitter | AlphaBlend | cyan | 0.15 | 0.01 | 10.0 | `core_beamage.mat` |
| `heal/beam/pet/once_start_end.pet` | PointEmitter | AlphaBlend | cyan | 0.15 | 0.01 | 10.0 | `zoom_distort_2.mat` |
| `heal/beam/pet/once_start_end.pet` | PointEmitter | AdditiveBlend | cyan | 0.3 | 0.01 | 209.732 | `lens_flare.mat` |
| `heal/beam/pet/once_start_end.pet` | PointEmitter | AlphaTest | cyan | 0.3 | 0.01 | 243.289 | `energy_scroll.mat` |
| `infused_weapons/pets/player_debuff/debuff_frameupper.pet` | LineEmitter | AdditiveBlend | cyan | 0.4∞ | 1.0 | 46.9799 | `shim_speedlineV.mat` |
| `infused_weapons/pets/player_debuff/debuff_frameupper.pet` | LineEmitter | AdditiveBlend | cyan | 0.8∞ | 1.0 | 20.0 | `frenzy.mat` |
| `infused_weapons/pets/player_debuff/debuff_frameupper.pet` | LineEmitter | Multiplicitive | cyan | 0.8∞ | 1.0 | 20.0 | `frenzy_mult.mat` |
| `infused_weapons/pets/power_up/frameupper.pet` | LineEmitter | AlphaBlend | cyan | 0.8∞ | 0.0004 | 10.0 | `ring1.mat` |
| `infused_weapons/pets/power_up/frameupper.pet` | LineEmitter | AdditiveBlend | cyan | 0.4∞ | 0.01 | 10.0 | `fireH.mat` |
| `infused_weapons/pets/power_up/frameupper.pet` | LineEmitter | AdditiveBlend | cyan | 0.3∞ | 0.0004 | 6.57718 | `zoom_distort_2.mat` |
| `infused_weapons/pets/power_up_beam/once_end_start.pet` | PointEmitter | AlphaBlend | cyan | 0.2 | 0.01 | 10.0 | `zoom_distort_2.mat` |
| `infused_weapons/pets/power_up_beam/once_end_start.pet` | PointEmitter | AlphaBlend | cyan | 0.3 | 0.01 | 133.018 | `ring1.mat` |
| `infused_weapons/pets/power_up_beam/once_end_start.pet` | PointEmitter | AlphaBlend | cyan | 0.3 | 0.01 | 209.732 | `ring2.mat` |
| `infused_weapons/pets/power_up_beam/once_end_start.pet` | PointEmitter | AdditiveBlend | cyan | 0.4 | 0.01 | 630.872 | `frenzy.mat` |
| `infused_weapons/pets/power_up_beam/once_start_end.pet` | PointEmitter | AlphaTest | cyan | 0.3 | 0.01 | 10.0 | `core_beamage.mat` |
| `infused_weapons/pets/power_up_beam/once_start_end.pet` | PointEmitter | AlphaBlend | cyan | 0.15 | 0.01 | 10.0 | `zoom_distort_2.mat` |
| `infused_weapons/pets/power_up_beam/once_start_end.pet` | PointEmitter | AdditiveBlend | cyan | 0.4 | 0.01 | 186.242 | `fireH.mat` |
| `infused_weapons/pets/power_up_beam/once_start_end.pet` | PointEmitter | AlphaTest | cyan | 0.5 | 0.01 | 454.698 | `wind_02.mat` |
| `infused_weapons/pets/power_up_beam/once_start_end.pet` | PointEmitter | AlphaBlend | cyan | 0.3 | 0.01 | 102.755 | `ring1.mat` |
| `infused_weapons/pets/power_up_beam/once_start_end.pet` | PointEmitter | AlphaBlend | cyan | 0.3 | 0.01 | 209.732 | `ring2.mat` |
| `infused_weapons/pets/power_up_beam/once_start_end.pet` | PointEmitter | AdditiveBlend | cyan | 0.4 | 0.01 | 630.872 | `frenzy.mat` |
| `space_vines/pet/aoe_grd/active_midline.pet` | PointEmitter | AlphaBlend | cyan | 0.5 | 0.01 | 10.0 | `meteor_rune_01.mat` |
| `space_vines/pet/aoe_grd/active_midline.pet` | PointEmitter | AlphaBlend | cyan | 0.25 | 0.01 | 10.0 | `warp_cirlce_3d.mat` |
| `space_vines/pet/aoe_grd/midline.pet` | PointEmitter | — | — | 1.0 | 0.01 | 2 0 10 Linear 1 10 Linear | `space_floor.mat` |
| `star_charges/fx/charges_buff.pet` | PointEmitter | AlphaTest | cyan | 6.0∞ | 0.15 | 0.149907 | `endurance_charge.mat` |
| `star_charges/fx/charges_buff.pet` | PointEmitter | AlphaTest | cyan | 6.0∞ | 0.15 | 0.149907 | `frenzy_charge.mat` |
| `star_charges/fx/charges_buff.pet` | PointEmitter | AlphaTest | cyan | 6.0∞ | 0.15 | 0.149907 | `power_charge.mat` |
| `star_charges/fx/maven_charge.pet` | PointEmitter | AlphaBlend | cyan | 1.0∞ | 1.0 | 8.14618 | `crystal_core.mat` |
| `star_charges/fx/maven_charge.pet` | SphereSurfaceEmitter | AdditiveBlend | cyan | 0.165∞ | 1.0 | 15.2369 | `sparkles.mat` |
| `star_charges/fx/maven_charge.pet` | PointEmitter | AlphaBlend | cyan | 1.0∞ | 1.0 | 7.04698 | `space_floor.mat` |
| `star_charges/fx/maven_charge.pet` | PointEmitter | AlphaTest | cyan | 6.0∞ | 0.15 | 0.149907 | `endurance_charge.mat` |
| `star_charges/fx/maven_charge.pet` | PointEmitter | AlphaTest | cyan | 6.0∞ | 0.15 | 0.149907 | `frenzy_charge.mat` |
| `star_charges/fx/maven_charge.pet` | PointEmitter | AlphaTest | cyan | 6.0∞ | 0.15 | 0.149907 | `power_charge.mat` |

#### `cannon_01/` — Lightning cannon AoE

| Rig (`.ao`) | default anim | animation events (time → particle) | referenced by |
|---|---|---|---|
| `cold_projectiles/c_projectile.ao` | `projectile` | impact: 0.00s impact_midline.pet / projectile: 0.00s projectile_midline.pet  ♪ impact: Impact / projectile: Proj.loop.ogg | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `cold_projectiles/on_hit.ao` | `impact` | impact: 0.00s impact_midline.pet / projectile: 0.00s projectile_midline.pet  ♪ impact: Impact / projectile: Proj.loop.ogg | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `fire_projectiles/aoe_impact.ao` | `impact` | impact: 0.00s impact_midline.pet / projectile: 0.00s projectile_midline.pet  ♪ impact: Impact / projectile: Proj.loop.ogg | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `fire_projectiles/f_projectile.ao` | `projectile` | projectile: 0.00s projectile_midline.pet  ♪ impact: Impact / projectile: Proj.loop.ogg | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |

| Particle (`.pet`) | emitter | blend | colour | life | emit | pps | texture |
|---|---|---|---|---|---|---|---|
| `cold_projectiles/pet/impact_midline.pet` | PointEmitter | — | — | 0.15 | 0.01 | 2 0 10 Linear 1 10 Linear | `zoom_distort_2.mat` |
| `cold_projectiles/pet/impact_midline.pet` | PointEmitter | — | — | 0.2 | 0.01 | 2 0 10 Linear 1 10 Linear | `warp_cirlce_3d.mat` |
| `cold_projectiles/pet/impact_midline.pet` | PointEmitter | — | — | 0.15 | 0.01 | 2 0 1.91591 Linear 1 1.91591 Linear | `core_explosion.mat` |
| `cold_projectiles/pet/impact_midline.pet` | SphereSurfaceEmitter | — | — | 0.6 | 0.05 | 2 0 698.322 Linear 1 698.322 Linear | `sparks.mat` |
| `cold_projectiles/pet/impact_midline.pet` | PointEmitter | — | — | 0.5 | 0.01 | 2 0 10 Linear 1 10 Linear | `sphere_shockwave.mat` |
| `cold_projectiles/pet/impact_midline.pet` | SphereEmitter | — | — | 0.8 | 0.01 | 2 0 1458.22 Linear 1 1458.22 Linear | `channel_smoke_02.mat` |
| `cold_projectiles/pet/impact_midline.pet` | PointEmitter | — | — | 0.5 | 0.05 | 2 0 261.745 Linear 1 261.745 Linear | `small_debris.mat` |
| `cold_projectiles/pet/impact_midline.pet` | PointEmitter | — | — | 0.35 | 0.01 | 2 0 20 Linear 1 20 Linear | `plated_ring_add.mat` |
| `cold_projectiles/pet/projectile_midline.pet` | PointEmitter | — | — | 0.75∞ | 0.01 | 2 0 10.5594 Linear 1 10.5594 Linear | `proj_tip.mat` |
| `cold_projectiles/pet/projectile_midline.pet` | PointEmitter | — | — | 1.0∞ | 1.0 | 2 0 33.237 Linear 1 33.237 Linear | `small_debris.mat` |
| `cold_projectiles/pet/projectile_midline.pet` | PointEmitter | — | — | 1.0∞ | 1.0 | 2 0 8.14195 Linear 1 8.14195 Linear | `small_debris.mat` |
| `cold_projectiles/pet/projectile_midline.pet` | PointEmitter | — | — | 0.4∞ | 0.01 | 2 0 4.26573 Linear 1 4.26573 Linear | `poison_shimmer.mat` |
| `cold_projectiles/pet/projectile_midline.pet` | PointEmitter | — | — | 1.0∞ | 0.01 | 2 0 37.5859 Linear 1 37.5859 Linear | `sparks.mat` |
| `cold_projectiles/pet/projectile_midline.pet` | PointEmitter | — | — | 1.0∞ | 1.0 | 2 0 1.83406 Linear 1 1.83406 Linear | `adda_ice.mat` |
| `cold_projectiles/pet/projectile_midline.pet` | PointEmitter | — | — | 0.6∞ | 0.6 | 2 0 20 Linear 1 20 Linear | `cloud_noise02.mat` |
| `cold_projectiles/pet/projectile_midline.pet` | PointEmitter | — | — | 1.5∞ | 1.0 | 7 0 20 Linear 0.166667 20 Linear 0.333333 20 Linear 0.5 20 Linear 0.666667 20 Linear 0.833333 20 Linear 1 20 Linear | `shockwave.mat` |
| `cold_projectiles/pet/projectile_midline.pet` | PointEmitter | — | — | 0.35∞ | 1.3 | 2 0 20 Linear 1 20 Linear | `plated_ring_add.mat` |
| `fire_projectiles/pet/impact_midline.pet` | PointEmitter | — | — | 0.3 | 0.01 | 2 0 10 Linear 1 10 Linear | `warp_cirlce_3d.mat` |
| `fire_projectiles/pet/impact_midline.pet` | PointEmitter | — | — | 0.1 | 0.01 | 2 0 1.91591 Linear 1 1.91591 Linear | `open_grad_core.mat` |
| `fire_projectiles/pet/impact_midline.pet` | SphereEmitter | — | — | 0.75 | 0.05 | 2 0 1510.07 Linear 1 1510.07 Linear | `sparks.mat` |
| `fire_projectiles/pet/impact_midline.pet` | PointEmitter | — | — | 0.6 | 0.01 | 2 0 300 Linear 1 300 Linear | `sphere_shockwave.mat` |
| `fire_projectiles/pet/impact_midline.pet` | PointEmitter | — | — | 0.6 | 0.05 | 2 0 93.6416 Linear 1 93.6416 Linear | `scream.mat` |
| `fire_projectiles/pet/impact_midline.pet` | PointEmitter | — | — | 0.6 | 0.01 | 2 0 10 Linear 1 10 Linear | `nova.mat` |
| `fire_projectiles/pet/impact_midline.pet` | PointEmitter | — | — | 0.2 | 0.01 | 2 0 280.201 Linear 1 280.201 Linear | `lens_flare.mat` |
| `fire_projectiles/pet/impact_midline.pet` | PointEmitter | — | — | 0.8 | 0.01 | 3 0 200 Linear 0.833333 200 Linear 1 200 Linear | `stroke.mat` |
| `fire_projectiles/pet/impact_midline.pet` | SphereEmitter | — | — | 1.0 | 0.01 | 2 0 6000 Linear 1 6000 Linear | `sparks_orbit.mat` |
| `fire_projectiles/pet/impact_midline.pet` | PointEmitter | — | — | 2.0 | 0.08 | 7 0 21.9227 Linear 0.166667 21.9227 Linear 0.333333 21.9227 Linear 0.5 21.9227 Linear 0.666667 21.9227 Linear 0.833333 21.9227 Linear 1 21.9227 Linear | `air_shockwave.mat` |
| `fire_projectiles/pet/impact_midline.pet` | PointEmitter | — | — | 1.5 | 0.01 | 3 0 2000 Linear 0.0378151 2000 Linear 1 2000 Linear | `rock_debris.mat` |
| `fire_projectiles/pet/impact_midline.pet` | PointEmitter | — | — | 0.6 | 0.01 | 2 0 10 Linear 1 10 Linear | `nova_aoe_fire.mat` |
| `fire_projectiles/pet/impact_midline.pet` | PointEmitter | — | — | 1.0 | 0.01 | 2 0 10 Linear 1 10 Linear | `waterdropcircledistortion2.mat` |
| `fire_projectiles/pet/projectile_midline.pet` | SphereSurfaceEmitter | — | — | 1.0∞ | 0.01 | 2 0 13.9384 Linear 1 13.9384 Linear | `supercaustics_gradient.mat` |
| `fire_projectiles/pet/projectile_midline.pet` | PointEmitter | — | — | 0.75∞ | 1.0 | 2 0 32.9574 Linear 1 32.9574 Linear | `sand2_prtcls.mat` |
| `fire_projectiles/pet/projectile_midline.pet` | PointEmitter | — | — | 0.15∞ | 0.01 | 2 0 26.8456 Linear 1 26.8456 Linear | `zoom_distort_2.mat` |
| `fire_projectiles/pet/projectile_midline.pet` | PointEmitter | — | — | 1.5∞ | 1.0 | 7 0 20 Linear 0.166667 20 Linear 0.333333 20 Linear 0.5 20 Linear 0.666667 20 Linear 0.833333 20 Linear 1 20 Linear | `shockwave.mat` |
| `fire_projectiles/pet/projectile_midline.pet` | PointEmitter | — | — | 0.6∞ | 1.1 | 3 0 10.8297 Linear 0.833333 10.8297 Linear 1 10.8297 Linear | `stroke.mat` |
| `fire_projectiles/pet/projectile_midline.pet` | LineEmitter | — | — | 2.0∞ | 0.01 | 3 0 14.4698 Linear 0.0378151 14.4698 Linear 1 14.4698 Linear | `rock_debris.mat` |

#### `carpet_bomb_01/` — Cold carpet bomb AoE (eye laser)

| Rig (`.ao`) | default anim | animation events (time → particle) | referenced by |
|---|---|---|---|
| `eyelaser.ao` | `start` | loop: 0.00s laser_end.pet; 0.00s laser_beam.pet; 0.00s laser_end.pet / start: 0.00s laser_beam.pet; 0.00s laser_end.pet; 0.00s laser_end.pet  ♪ loop: Laser.loop.ogg / start: Start | `mavenbrainboss.ot (.ot)`, `mavenbrainbossgauntlet.ot (.ot)` |
| `eyelaser_aoe.ao` | `loop` | loop: 0.00s laser_aoe_cyl.pet  ♪ loop: LaserImpact.loop.ogg | `invisiblefiremovedaemonmaventargetbase.ot (.ot)` |

| Particle (`.pet`) | emitter | blend | colour | life | emit | pps | texture |
|---|---|---|---|---|---|---|---|
| `pet/eyelaser/laser_beam.pet` | LineEmitter | AdditiveBlend | cyan | 0.412∞ | 0.1 | 49.992 | `fire_bits_2X2.mat` |
| `pet/eyelaser/laser_beam.pet` | PointEmitter | AlphaBlend | cyan | 0.15∞ | 0.01 | 6.06936 | `zoom_distort_2.mat` |
| `pet/eyelaser/laser_beam.pet` | PointEmitter | AlphaTest | cyan | 0.3∞ | 0.01 | 8.79195 | `energydots_core.mat` |
| `pet/eyelaser/laser_end.pet` | PointEmitter | AlphaBlend | cyan | 0.458∞ | 0.4 | 11.6014 | `space_floor.mat` |
| `pet/eyelaser/laser_end.pet` | PointEmitter | AlphaBlend | cyan | 0.412∞ | 0.1 | 49.992 | `fire_bits_2X2.mat` |
| `pet/eyelaser/laser_end.pet` | PointEmitter | AdditiveBlend | cyan | 0.3∞ | 0.01 | 7.98658 | `lens_flare.mat` |
| `pet/eyelaser_aoe/laser_aoe_cyl.pet` | PointEmitter | AlphaBlend | cyan | 0.719∞ | 0.01 | 4.29778 | `multi_wave02.mat` |
| `pet/eyelaser_aoe/laser_aoe_cyl.pet` | PointEmitter | AlphaBlend | cyan | 0.706∞ | 0.01 | 11.6685 | `air_shockwave.mat` |
| `pet/eyelaser_aoe/laser_aoe_cyl.pet` | PointEmitter | AdditiveBlend | cyan | 0.5∞ | 0.01 | 5.57047 | `sphere_cosmic.mat` |
| `pet/eyelaser_aoe/laser_aoe_cyl.pet` | PointEmitter | AlphaBlend | cyan | 0.15∞ | 0.01 | 6.06936 | `zoom_distort_2.mat` |
| `pet/eyelaser_aoe/laser_aoe_cyl.pet` | PointEmitter | AlphaTest | cyan | 1.5∞ | 0.05 | 39.915 | `sparks.mat` |

#### `centrepiece/` — Arena centrepiece

| Rig (`.ao`) | default anim | animation events (time → particle) | referenced by |
|---|---|---|---|
| `centrepiece.ao` | `active_idle` | fadein: 0.00s fadein_midup.pet; 0.00s fadein_btmup.pet / fadeout: 0.00s fadeout_midup.pet; 0.00s fadeout_btmup.pet  ♪ fadein: CentrePieceFadeIn / fadeout: CentrePieceFadeOut | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `centrepiece_off.ao` | `fadeout_idle` | fadein: 0.00s fadein_midup.pet; 0.00s fadein_btmup.pet / fadeout: 0.00s fadeout_midup.pet; 0.00s fadeout_btmup.pet  ♪ fadein: CentrePieceFadeIn / fadeout: CentrePieceFadeOut | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |

| Particle (`.pet`) | emitter | blend | colour | life | emit | pps | texture |
|---|---|---|---|---|---|---|---|
| `pet/fadein_btmup.pet` | SphereSurfaceEmitter | AdditiveBlend | cyan | 0.6 | 0.1 | 151.734 | `sphere_cosmic.mat` |
| `pet/fadein_btmup.pet` | SphereSurfaceEmitter | AlphaBlend | cyan | 0.3 | 0.27 | 500.0 | `sand1_prtcls.mat` |
| `pet/fadein_btmup.pet` | PointEmitter | AlphaBlend | cyan | 0.3 | 0.01 | 10.0 | `warp_cirlce_3d.mat` |
| `pet/fadein_btmup.pet` | SphereEmitter | AlphaTest | cyan | 1.0 | 0.1 | 500.0 | `sparkling.mat` |
| `pet/fadein_btmup.pet` | PointEmitter | AlphaTest | cyan | 1.0 | 0.05 | 1678.32 | `sparkling.mat` |
| `pet/fadein_midup.pet` | PointEmitter | AdditiveBlend | cyan | 0.6 | 0.01 | 10.0 | `mars_ring.mat` |
| `pet/fadein_midup.pet` | PointEmitter | AlphaBlend | cyan | 0.15 | 0.01 | 4.63087 | `zoom_distort_2.mat` |
| `pet/fadein_midup.pet` | PointEmitter | AdditiveBlend | cyan | 2.5 | 0.01 | 372.832 | `wind_02.mat` |
| `pet/fadein_midup.pet` | SphereSurfaceEmitter | AdditiveBlend | cyan | 0.4∞ | 0.1 | 99.6504 | `sparkles.mat` |
| `pet/fadeout_btmup.pet` | PointEmitter | AdditiveBlend | cyan | 0.6 | 0.1 | 151.734 | `sphere_cosmic.mat` |
| `pet/fadeout_btmup.pet` | SphereEmitter | AlphaBlend | cyan | 0.3 | 0.27 | 500.0 | `sand1_prtcls.mat` |
| `pet/fadeout_btmup.pet` | PointEmitter | AlphaBlend | cyan | 0.3 | 0.01 | 10.0 | `warp_cirlce_3d.mat` |
| `pet/fadeout_btmup.pet` | PointEmitter | AlphaTest | cyan | 1.0 | 0.05 | 1678.32 | `sparkling.mat` |
| `pet/fadeout_btmup.pet` | PointEmitter | AlphaTest | cyan | 1.0 | 0.05 | 1678.32 | `sparkling.mat` |
| `pet/fadeout_midup.pet` | PointEmitter | AdditiveBlend | cyan | 1.0 | 0.01 | 10.0 | `mars_ring.mat` |
| `pet/fadeout_midup.pet` | PointEmitter | AlphaBlend | cyan | 0.8 | 0.05 | 26.2238 | `scream.mat` |
| `pet/fadeout_midup.pet` | PointEmitter | AlphaBlend | cyan | 0.15 | 0.01 | 4.63087 | `zoom_distort_2.mat` |
| `pet/fadeout_midup.pet` | PointEmitter | AdditiveBlend | cyan | 0.6 | 0.01 | 2.44755 | `beam_flare.mat` |
| `pet/fadeout_midup.pet` | PointEmitter | AdditiveBlend | cyan | 0.5 | 0.01 | 10.0 | `shockwave_sphere.mat` |

#### `envoy/` — Envoy NPC visuals

| Rig (`.ao`) | default anim | animation events (time → particle) | referenced by |
|---|---|---|---|
| `act_teleport_in.ao` | `animate` | animate: 0.00s fadein_cyl.pet; 0.00s fadein_grd.pet  ♪ animate: TeleportIn | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `act_teleport_out.ao` | `animate` | animate: 0.00s act_buildup.pet; 1.13s act_puf.pet  ♪ animate: TeleportOut | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `shield.ao` | `start` | end: 0.00s shield_mid_end.pet; 0.23s shield_puf_end.pet / loop: 0.00s shield_mid.pet; 0.00s shield_circ.pet / start: 0.00s shield_mid_start.pet; 0.00s shield_circ_start.pet  ♪ end: ShieldEndB, ShieldEnd / loop: Shield.loop.ogg / start: ShieldStart | `mavenbrainboss.ot (.ot)`, `mavenbrainbossgauntlet.ot (.ot)` |

| Particle (`.pet`) | emitter | blend | colour | life | emit | pps | texture |
|---|---|---|---|---|---|---|---|
| `pets/act_buildup.pet` | PointEmitter | DownScaledAlphaBlend | cyan | 0.21 | 1.0 | 52.75 | `smoke.mat` |
| `pets/act_buildup.pet` | PointEmitter | DownScaledAlphaBlend | cyan | 0.21 | 1.0 | 27.4095 | `shim_Rad2.mat` |
| `pets/act_puf.pet` | PointEmitter | DownScaledAlphaBlend | cyan | 2.0 | 0.01 | 1177.51 | `smoke.mat` |
| `pets/act_puf.pet` | PointEmitter | AdditiveBlend | cyan | 0.299 | 0.01 | 10.0 | `flare02_5x5.mat` |
| `pets/act_puf.pet` | SphereSurfaceEmitter | AlphaTest | cyan | 0.676 | 0.01 | 3289.27 | `sparkling.mat` |
| `pets/base_smoke.pet` | PointEmitter | DownScaledAlphaBlend | cyan | 2.0∞ | 0.1 | 38.0424 | `smoke.mat` |
| `pets/cast_hand.pet` | PointEmitter | DownScaledAlphaBlend | cyan | 0.545 | 0.15 | 331.988 | `smoke.mat` |
| `pets/cast_hand.pet` | PointEmitter | AlphaTest | cyan | 0.555 | 0.15 | 297.223 | `sparkling.mat` |
| `pets/cast_hand.pet` | PointEmitter | AlphaBlend | cyan | 0.445 | 0.01 | 10.0 | `ring_2_7.mat` |
| `pets/fadein_cyl.pet` | CylinderEmitter | AlphaTest | cyan | 0.555 | 0.35 | 20.8187 | `sparkling.mat` |
| `pets/fadein_cyl.pet` | PointEmitter | AlphaBlend | cyan | 0.283 | 0.01 | 3.56071 | `light_gradient_white.mat` |
| `pets/fadein_cyl.pet` | PointEmitter | DownScaledAlphaBlend | cyan | 0.545 | 0.2 | 331.988 | `smoke.mat` |
| `pets/fadein_grd.pet` | CylinderEmitter | DownScaledAlphaBlend | cyan | 2.0 | 0.1 | 331.988 | `smoke.mat` |
| `pets/fadein_grd.pet` | SphereSurfaceEmitter | AlphaTest | cyan | 1.0 | 0.01 | 3289.27 | `sparkling.mat` |
| `pets/fadein_grd.pet` | PointEmitter | AlphaBlend | cyan | 0.5 | 0.01 | 10.0 | `caustics.mat` |
| `pets/fadeout_bwap.pet` | PointEmitter | AlphaBlend | cyan | 0.391 | 0.01 | 3.56071 | `light_gradient_white.mat` |
| `pets/fadeout_cyl.pet` | CylinderEmitter | DownScaledAlphaBlend | cyan | 1.0 | 0.3 | 105.918 | `smoke_explode.mat` |
| `pets/fadeout_cyl.pet` | CylinderEmitter | AlphaBlend | cyan | 0.602 | 0.3 | 46.5389 | `poison_shimmer.mat` |
| `pets/fadeout_cyl.pet` | CylinderEmitter | AlphaTest | cyan | 0.555 | 0.3 | 93.1692 | `sparkling.mat` |
| `pets/fadeout_zwoop.pet` | PointEmitter | AlphaBlend | cyan | 1.3 | 0.01 | 125.398 | `ring_1_12.mat` |
| `pets/fadeout_zwoop.pet` | PointEmitter | AlphaBlend | cyan | 1.25 | 0.01 | 128.02 | `ring_1_12.mat` |
| `pets/fadeout_zwoop.pet` | PointEmitter | AlphaBlend | cyan | 0.6 | 1.25 | 20.7803 | `suck01_8x8.mat` |
| `pets/grd_smoke.pet` | PointEmitter | DownScaledAlphaBlend | cyan | 2.0∞ | 0.1 | 11.1817 | `smoke.mat` |
| `pets/head_wisps.pet` | PointEmitter | AdditiveBlend | cyan | 1.3∞ | 0.5 | 5.85054 | `blood_wisp.mat` |
| `pets/head_wisps.pet` | PointEmitter | AdditiveBlend | cyan | 2.0∞ | 1.0 | 2.65071 | `neuron_03_8X8.mat` |
| `pets/shield_circ.pet` | CircleEmitter | DownScaledAlphaBlend | cyan | 1.0∞ | 1.0 | 36.5569 | `smoke.mat` |
| `pets/shield_circ.pet` | CircleEmitter | DownScaledAlphaBlend | cyan | 2.0∞ | 0.6 | 18.8294 | `smoke_explode.mat` |
| `pets/shield_circ.pet` | CircleEmitter | AlphaTest | cyan | 0.555∞ | 0.6 | 137.517 | `sparkling.mat` |
| `pets/shield_circ_start.pet` | CircleEmitter | DownScaledAlphaBlend | cyan | 0.503 | 0.5 | 36.5569 | `smoke.mat` |
| `pets/shield_circ_start.pet` | CircleEmitter | DownScaledAlphaBlend | cyan | 0.592 | 0.5 | 18.8294 | `smoke_explode.mat` |
| `pets/shield_circ_start.pet` | CircleEmitter | AlphaTest | cyan | 0.555 | 0.5 | 53.0026 | `sparkling.mat` |
| `pets/shield_mid.pet` | PointEmitter | AlphaBlend | cyan | 2.0∞ | 0.01 | 2.03138 | `shield_field.mat` |
| `pets/shield_mid.pet` | PointEmitter | AlphaBlend | cyan | 2.0∞ | 0.01 | 1.92816 | `refraction.mat` |
| `pets/shield_mid.pet` | SphereSurfaceEmitter | AlphaTest | cyan | 0.555∞ | 0.6 | 137.517 | `sparkling.mat` |
| `pets/shield_mid.pet` | PointEmitter | AdditiveBlend | cyan | 1.3∞ | 0.01 | 3.88935 | `ring_1_12.mat` |
| `pets/shield_mid_end.pet` | PointEmitter | AlphaBlend | cyan | 0.356 | 0.01 | 247.2 | `shield_field.mat` |
| `pets/shield_mid_end.pet` | PointEmitter | AlphaBlend | cyan | 0.32 | 0.01 | 2.03138 | `refraction.mat` |
| `pets/shield_mid_end.pet` | PointEmitter | AdditiveBlend | deep blue | 0.356 | 0.01 | 10.0 | `distortion_gradiant.mat` |
| `pets/shield_mid_start.pet` | PointEmitter | AlphaBlend | cyan | 0.6 | 0.01 | 247.2 | `shield_field.mat` |
| `pets/shield_mid_start.pet` | PointEmitter | AlphaBlend | cyan | 0.6 | 0.01 | 2.03138 | `refraction.mat` |
| `pets/shield_mid_start.pet` | SphereSurfaceEmitter | AlphaTest | cyan | 1.0 | 0.01 | 3289.27 | `sparkling.mat` |
| `pets/shield_mid_start.pet` | PointEmitter | AdditiveBlend | cyan | 0.576 | 0.01 | 222.0 | `ring_1_12.mat` |
| `pets/shield_mid_start.pet` | PointEmitter | AdditiveBlend | deep blue | 0.566 | 0.01 | 10.0 | `grad_1_3.mat` |
| `pets/shield_mid_start.pet` | SphereSurfaceEmitter | DownScaledAlphaBlend | cyan | 2.0 | 0.1 | 331.988 | `smoke.mat` |
| `pets/shield_mid_start.pet` | SphereSurfaceEmitter | AlphaBlend | cyan | 0.163 | 0.1 | 331.988 | `distortion_gradiant.mat` |
| `pets/shield_mid_start.pet` | PointEmitter | AlphaBlend | cyan | 1.0 | 0.01 | 10.0 | `ring_2_7.mat` |
| `pets/shield_puf_end.pet` | PointEmitter | DownScaledAlphaBlend | cyan | 2.0 | 0.01 | 2222.0 | `smoke.mat` |
| `pets/shield_puf_end.pet` | PointEmitter | AdditiveBlend | cyan | 0.299 | 0.01 | 10.0 | `flare02_5x5.mat` |
| `pets/shield_puf_end.pet` | PointEmitter | AdditiveBlend | deep blue | 0.665 | 0.01 | 10.0 | `grad_1_3.mat` |
| `pets/shield_puf_end.pet` | PointEmitter | AlphaBlend | cyan | 1.0 | 0.01 | 10.0 | `ring_2_7.mat` |

#### `explosion/` — Generic explosion

| Rig (`.ao`) | default anim | animation events (time → particle) | referenced by |
|---|---|---|---|
| `explosion.ao` | `once` | once: 0.00s once_grdup.pet; 0.00s once_midline.pet  ♪ once: Explosion | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |

| Particle (`.pet`) | emitter | blend | colour | life | emit | pps | texture |
|---|---|---|---|---|---|---|---|
| `pet/once_grdup.pet` | PointEmitter | AlphaBlend | cyan | 0.5 | 0.01 | 119.122 | `multi_wave02.mat` |
| `pet/once_midline.pet` | PointEmitter | AlphaBlend | cyan | 0.3 | 0.01 | 10.0 | `warp_cirlce_3d.mat` |
| `pet/once_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.6 | 0.01 | 10.0 | `mars_ring.mat` |
| `pet/once_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.3 | 0.01 | 10.0 | `grad_mars_flash.mat` |
| `pet/once_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.3 | 0.01 | 20.0 | `sphere_shockwave.mat` |
| `pet/once_midline.pet` | PointEmitter | AlphaTest | cyan | 0.25 | 0.01 | 1.91591 | `open_grad_core.mat` |
| `pet/once_midline.pet` | PointEmitter | AlphaBlend | cyan | 0.3 | 0.01 | 10.0 | `zoom_distort_2.mat` |
| `pet/once_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.2 | 0.01 | 122.257 | `flare_sparks.mat` |
| `pet/once_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.15 | 0.01 | 1.91591 | `core_flare.mat` |
| `pet/once_midline.pet` | PointEmitter | Multiplicitive | cyan | 0.5 | 0.01 | 12.7798 | `open_orb_bg.mat` |
| `pet/once_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.75 | 0.01 | 10.0 | `sphere_shockwave.mat` |
| `pet/once_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.6 | 0.01 | 10.0 | `sphere_cosmic.mat` |
| `pet/once_midline.pet` | SphereSurfaceEmitter | AlphaTest | cyan | 1.75 | 0.05 | 1678.32 | `sparks.mat` |
| `pet/once_midline.pet` | SphereSurfaceEmitter | AlphaTest | cyan | 1.75 | 0.05 | 1678.32 | `sparks.mat` |
| `pet/once_midline.pet` | PointEmitter | AlphaBlend | cyan | 0.65 | 0.01 | 361.998 | `cosmic_splash.mat` |
| `pet/once_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.2 | 0.01 | 958.73 | `pulses.mat` |

#### `idle_relaxed_01/` — Idle stance 2 (relaxed)

| Rig (`.ao`) | default anim | animation events (time → particle) | referenced by |
|---|---|---|---|
| `rig.ao` | `idle` | idle: 0.00s fwdline.pet; 0.00s idle_head.pet; 0.00s orbit.pet; 0.00s orbit.pet; 0.00s orbit.pet; 0.00s grd_shock.pet; 0.00s orbit.pet  ♪ idle: Relaxed.loop.ogg | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |

| Particle (`.pet`) | emitter | blend | colour | life | emit | pps | texture |
|---|---|---|---|---|---|---|---|
| `pet/aggro_impact.pet` | PointEmitter | — | cyan | 0.6 | 0.01 | 3.6 | `influence_ringwave.mat` |
| `pet/aggro_impact.pet` | PointEmitter | — | cyan | 0.6 | 0.01 | 91.703 | `sphere_power.mat` |
| `pet/aggro_impact.pet` | PointEmitter | — | cyan | 0.5 | 0.01 | 11.718 | `caustics.mat` |
| `pet/aggro_impact.pet` | PointEmitter | — | cyan | 0.6 | 0.01 | 10.0 | `nova_aoe_water.mat` |
| `pet/aggro_impact.pet` | SphereSurfaceEmitter | — | cyan | 2.0 | 0.01 | 8000.0 | `rock_debris.mat` |
| `pet/aggro_impact.pet` | PointEmitter | — | cyan | 1.0 | 0.01 | 344.132 | `hires_shockwave.mat` |
| `pet/aggro_impact.pet` | SphereSurfaceEmitter | — | cyan | 3.0 | 0.01 | 2000.0 | `sparks_orbit.mat` |
| `pet/aggro_impact.pet` | PointEmitter | — | cyan | 1.54 | 0.08 | 10.3057 | `air_shockwave.mat` |
| `pet/aggro_impact.pet` | PointEmitter | — | cyan | 1.5 | 0.01 | 200.0 | `AuraStarMap.mat` |
| `pet/aggro_impact.pet` | PointEmitter | — | cyan | 0.05 | 0.6 | 73.3624 | `shim_speedlineH.mat` |
| `pet/aggro_impact.pet` | SphereEmitter | — | cyan | 1.0 | 0.01 | 2000.0 | `clean_cut_distortion_ring.mat` |
| `pet/circle.pet` | CircleEmitter | Multiplicitive | cyan | 2.0∞ | 0.01 | 41.2192 | `black_wisps.mat` |
| `pet/fwdline.pet` | PointEmitter | AlphaBlend | cyan | 0.3∞ | 0.01 | 6.97987 | `zoom_distort_2.mat` |
| `pet/fwdline.pet` | PointEmitter | Multiplicitive | cyan | 0.5∞ | 0.01 | 3.69128 | `open_orb_bg.mat` |
| `pet/fwdline.pet` | PointEmitter | AdditiveBlend | cyan | 1.0∞ | 0.01 | 1.67785 | `sphere_cosmic.mat` |
| `pet/fwdline.pet` | SphereSurfaceEmitter | AlphaTest | cyan | 3.0∞ | 0.05 | 14.7562 | `sparks.mat` |
| `pet/fwdline.pet` | PointEmitter | AdditiveBlend | cyan | 1.0∞ | 1.0 | 3.10581 | `sphere_power.mat` |
| `pet/fwdline.pet` | SphereSurfaceEmitter | AlphaTest | cyan | 2.0∞ | 0.01 | 30.3999 | `rock_debris.mat` |
| `pet/fwdline.pet` | PointEmitter | AlphaBlend | cyan | 1.0∞ | 1.0 | 6.0262 | `bubble_colour.mat` |
| `pet/grd_shock.pet` | PointEmitter | AdditiveBlend | cyan | 1.54∞ | 0.08 | 10.3057 | `air_shockwave.mat` |
| `pet/grd_shock.pet` | PointEmitter | AlphaBlend | cyan | 0.5∞ | 0.01 | 11.718 | `caustics.mat` |
| `pet/grdup.pet` | PointEmitter | AlphaBlend | cyan | 2.0∞ | 0.01 | 2.95302 | `space_floor.mat` |
| `pet/grdup.pet` | SphereSurfaceEmitter | AlphaTest | cyan | 1.75∞ | 0.05 | 33.7916 | `sparks.mat` |
| `pet/grdup.pet` | PointEmitter | Multiplicitive | cyan | 3.0∞ | 0.01 | 5.0655 | `wave_grd.mat` |
| `pet/grdup.pet` | SphereSurfaceEmitter | AlphaTest | cyan | 1.75∞ | 0.05 | 5.90246 | `sparks.mat` |
| `pet/grdup.pet` | PointEmitter | AdditiveBlend | cyan | 10.0∞ | 1.0 | 0.375546 | `air_trail.mat` |
| `pet/grdup.pet` | PointEmitter | AlphaBlend | cyan | 1.0∞ | 1.0 | 7.29458 | `black_hole_field.mat` |
| `pet/idle_head.pet` | PointEmitter | AdditiveBlend | cyan | 3.0∞ | 1.0 | 0.815774 | `blink_holy_shine.mat` |
| `pet/idle_head.pet` | PointEmitter | AlphaBlend | cyan | 3.0∞ | 0.5 | 2.79476 | `air_shockwave_celestial.mat` |
| `pet/idle_head.pet` | PointEmitter | AdditiveBlend | cyan | 0.3∞ | 1.0 | 10.0 | `blue_lens_flare.mat` |
| `pet/orbit.pet` | PointEmitter | AlphaTest | cyan | 0.4∞ | 0.01 | 4.26573 | `open_grad_core.mat` |
| `pet/orbit.pet` | PointEmitter | AdditiveBlend | cyan | 0.8∞ | 1.0 | 2.78261 | `RING.mat` |
| `pet/orbit.pet` | PointEmitter | AdditiveBlend | cyan | 1.0∞ | 0.01 | 3.47826 | `ring_rays.mat` |
| `pet/orbit.pet` | PointEmitter | AdditiveBlend | cyan | 5.0∞ | 1.0 | 3.31878 | `sparks_orbit.mat` |

#### `landed_teleport/` — Landed teleport

| Particle (`.pet`) | emitter | blend | colour | life | emit | pps | texture |
|---|---|---|---|---|---|---|---|
| `pet/tele_burst1.pet` | PointEmitter | AdditiveBlend | cyan | 0.3 | 0.01 | 248.157 | `sphere_cosmic.mat` |
| `pet/tele_burst1.pet` | PointEmitter | AlphaBlend | cyan | 0.2 | 0.01 | 4.63087 | `zoom_distort_2.mat` |
| `pet/tele_burst1.pet` | SphereEmitter | AlphaBlend | cyan | 1.0 | 0.01 | 1395.97 | `sand1_prtcls.mat` |
| `pet/tele_in_boom.pet` | PointEmitter | AlphaBlend | cyan | 0.2 | 0.01 | 10.0 | `zoom_distort_2.mat` |
| `pet/tele_in_boom.pet` | PointEmitter | AlphaBlend | cyan | 0.3 | 0.01 | 10.0 | `warp_cirlce_3d.mat` |
| `pet/tele_in_boom.pet` | PointEmitter | AdditiveBlend | cyan | 0.5 | 0.01 | 143.232 | `sphere_cosmic.mat` |
| `pet/tele_in_boom.pet` | PointEmitter | AlphaBlend | cyan | 0.3 | 0.05 | 26.2238 | `scream.mat` |
| `pet/tele_out_boom.pet` | PointEmitter | AlphaBlend | cyan | 0.2 | 0.01 | 10.0 | `zoom_distort_2.mat` |
| `pet/tele_out_boom.pet` | PointEmitter | AlphaBlend | cyan | 0.3 | 0.01 | 10.0 | `warp_cirlce_3d.mat` |
| `pet/tele_out_boom.pet` | PointEmitter | AdditiveBlend | cyan | 0.5 | 0.01 | 143.232 | `sphere_cosmic.mat` |

#### `memory_game/` — Maven memory game (teleport / memory)

| Rig (`.ao`) | default anim | animation events (time → particle) | referenced by |
|---|---|---|---|
| `arena_platform/reveal_platform.ao` | `—` | appear: 2.15s flash_line_appear.pet / flash: 0.00s flash_line.pet; 0.00s flash_line.pet; 0.00s flash_line.pet / flash_fail: 0.00s fail_emit .pet; 0.00s fail_emit .pet; 0.00s fail_emit .pet / flash_start: 0.00s flash_line.pet; 0.00s flash_line.pet; 0.00s flash_line.pet; 0.45s flash_start.pet; 0.46s flash_start.pet; 0.46s flash_start.pet / flash_success: 0.06s line_emit.pet; 0.06s line_emit.pet; 0.06s line_emit.pet  ♪ appear: Appear / flash: Flash / flash_fail: FlashFail / flash_start: Flash / flash_success: FlashSuccess | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `dmg_circle/dmg_circle.ao` | `loop` | explode: 0.00s explode_fwdline.pet / loop: 0.00s loop_fwdline.pet; 0.00s loop_circleAxis.pet  ♪ explode: DmgCircleExplode / loop: DmgCircle.loop.ogg | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |

| Particle (`.pet`) | emitter | blend | colour | life | emit | pps | texture |
|---|---|---|---|---|---|---|---|
| `arena_platform/pet/fail_emit .pet` | LineEmitter | AdditiveBlend | cyan | 1.0 | 0.01 | 2174.67 | `sparks_red.mat` |
| `arena_platform/pet/fail_emit .pet` | LineEmitter | AlphaBlend | cyan | 1.0 | 0.01 | 2000.0 | `poison_shimmer.mat` |
| `arena_platform/pet/fail_emit .pet` | LineEmitter | AlphaTest | cyan | 1.0 | 0.01 | 3000.0 | `snowblobs.mat` |
| `arena_platform/pet/fail_emit .pet` | LineEmitter | AlphaTest | cyan | 0.4 | 0.1 | 100.873 | `black_flame.mat` |
| `arena_platform/pet/flash_line.pet` | LineEmitter | AdditiveBlend | cyan | 1.0 | 0.1 | 323.144 | `ice_wisp.mat` |
| `arena_platform/pet/flash_line.pet` | LineEmitter | AdditiveBlend | cyan | 1.35 | 0.01 | 1330.3 | `sparks_purple.mat` |
| `arena_platform/pet/flash_line.pet` | LineEmitter | AlphaBlend | cyan | 1.0 | 0.01 | 2000.0 | `poison_shimmer.mat` |
| `arena_platform/pet/flash_line_appear.pet` | LineEmitter | AdditiveBlend | cyan | 1.0 | 0.3 | 60.3377 | `ice_wisp_white.mat` |
| `arena_platform/pet/flash_line_appear.pet` | LineEmitter | AdditiveBlend | cyan | 1.35 | 0.03 | 2000.0 | `sparks_white.mat` |
| `arena_platform/pet/flash_line_appear.pet` | LineEmitter | AlphaBlend | cyan | 1.0 | 0.01 | 2000.0 | `poison_shimmer.mat` |
| `arena_platform/pet/flash_start.pet` | LineEmitter | AlphaTest | cyan | 3.0 | 2.0 | 14.9779 | `sparks.mat` |
| `arena_platform/pet/flash_start.pet` | LineEmitter | AdditiveBlend | cyan | 1.5 | 2.0 | 7.07424 | `fire_flare_5x5.mat` |
| `arena_platform/pet/line_emit.pet` | LineEmitter | AdditiveBlend | cyan | 1.0 | 0.01 | 2174.67 | `sparks_green.mat` |
| `arena_platform/pet/line_emit.pet` | LineEmitter | AdditiveBlend | cyan | 1.35 | 0.01 | 1330.3 | `sparks_blue.mat` |
| `arena_platform/pet/line_emit.pet` | LineEmitter | AlphaBlend | cyan | 1.0 | 0.01 | 2000.0 | `poison_shimmer.mat` |
| `debuff/pet/frameupper.pet` | LineEmitter | AlphaBlend | cyan | 1.0∞ | 0.5 | 71.9041 | `fire_bits_2X2.mat` |
| `debuff/pet/frameupper.pet` | LineEmitter | AlphaTestNoGI | cyan | 1.0∞ | 0.01 | 27.2664 | `sparkling.mat` |
| `debuff/pet/frameupper.pet` | LineEmitter | AlphaBlend | cyan | 1.0∞ | 0.5 | 9.10576 | `poison_shimmer.mat` |
| `dmg_circle/pet/explode_fwdline.pet` | PointEmitter | AlphaBlend | cyan | 0.3 | 0.01 | 10.0 | `warp_cirlce_3d.mat` |
| `dmg_circle/pet/explode_fwdline.pet` | PointEmitter | AdditiveBlend | cyan | 0.6 | 0.01 | 10.0 | `mars_ring.mat` |
| `dmg_circle/pet/explode_fwdline.pet` | PointEmitter | AlphaTest | cyan | 0.3 | 0.01 | 1.91591 | `purple_grad_core.mat` |
| `dmg_circle/pet/explode_fwdline.pet` | PointEmitter | AlphaBlend | cyan | 0.15 | 0.01 | 10.0 | `zoom_distort_2.mat` |
| `dmg_circle/pet/explode_fwdline.pet` | PointEmitter | AlphaTest | cyan | 1.75 | 0.05 | 1678.32 | `sparks.mat` |
| `dmg_circle/pet/explode_fwdline.pet` | PointEmitter | AlphaTest | cyan | 1.75 | 0.05 | 1678.32 | `sparks.mat` |
| `dmg_circle/pet/explode_fwdline.pet` | PointEmitter | AlphaBlend | cyan | 0.65 | 0.01 | 361.998 | `cosmic_splash.mat` |
| `dmg_circle/pet/explode_fwdline.pet` | PointEmitter | AdditiveBlend | cyan | 1.54 | 0.08 | 48.9083 | `air_shockwave.mat` |
| `dmg_circle/pet/explode_fwdline.pet` | PointEmitter | AlphaBlend | cyan | 0.6 | 0.01 | 10.0 | `nova_aoe_water.mat` |
| `dmg_circle/pet/explode_fwdline.pet` | PointEmitter | AdditiveBlend | cyan | 1.0 | 0.08 | 20.0 | `waterdropcircledistortion2.mat` |
| `dmg_circle/pet/explode_fwdline.pet` | PointEmitter | AlphaTest | cyan | 1.0 | 0.01 | 282.969 | `nuke_Base_purpleGlow.mat` |
| `dmg_circle/pet/explode_fwdline.pet` | PointEmitter | AlphaTest | cyan | 1.0 | 0.01 | 10.0 | `sharp_wave.mat` |
| `dmg_circle/pet/explode_fwdline.pet` | PointEmitter | AlphaBlend | cyan | 0.6 | 0.01 | 192.14 | `scream.mat` |
| `dmg_circle/pet/explode_fwdline.pet` | PointEmitter | AlphaBlend | cyan | 1.3 | 0.01 | 192.14 | `scream_HP.mat` |
| `dmg_circle/pet/explode_fwdline.pet` | PointEmitter | AdditiveBlend | cyan | 1.1 | 0.01 | 10.0 | `crk_adda.mat` |
| `dmg_circle/pet/explode_fwdline.pet` | PointEmitter | AlphaBlend | cyan | 2.5 | 0.01 | 11.5607 | `burnt_grd.mat` |
| `dmg_circle/pet/explode_fwdline.pet` | PointEmitter | AdditiveBlend | cyan | 0.3 | 0.01 | 200.0 | `lens_flare.mat` |
| `dmg_circle/pet/explode_fwdline.pet` | PointEmitter | AdditiveBlend | cyan | 1.0 | 0.01 | 500.0 | `wave_grd.mat` |
| `dmg_circle/pet/explode_fwdline.pet` | PointEmitter | AlphaTest | cyan | 3.0 | 0.05 | 1678.32 | `sparks.mat` |
| `dmg_circle/pet/explode_fwdline.pet` | PointEmitter | AlphaTest | cyan | 1.0 | 0.01 | 1528.38 | `azure_impact.mat` |
| `dmg_circle/pet/loop_circleaxis.pet` | CircleAxisEmitter | AlphaTest | cyan | 3.0∞ | 0.05 | 43.9735 | `sparks.mat` |
| `dmg_circle/pet/loop_circleaxis.pet` | CircleAxisEmitter | AdditiveBlend | cyan | 3.0∞ | 1.0 | 20.0 | `fire_flare_5x5.mat` |
| `dmg_circle/pet/loop_fwdline.pet` | PointEmitter | AlphaBlend | cyan | 2.0∞ | 1.0 | 1.4094 | `circle_ring.mat` |
| `dmg_circle/pet/loop_fwdline.pet` | PointEmitter | AlphaBlend | cyan | 1.0∞ | 1.0 | 2.08054 | `distortion.mat` |
| `dmg_circle/pet/loop_fwdline.pet` | PointEmitter | AdditiveBlend | cyan | 2.0∞ | 1.0 | 1.87919 | `circle_ring.mat` |
| `teleport/pet/tele_burst1.pet` | PointEmitter | AdditiveBlend | cyan | 0.3 | 0.01 | 248.157 | `sphere_cosmic.mat` |
| `teleport/pet/tele_burst1.pet` | PointEmitter | AlphaBlend | cyan | 0.2 | 0.01 | 4.63087 | `zoom_distort_2.mat` |
| `teleport/pet/tele_burst1.pet` | SphereEmitter | AlphaBlend | cyan | 1.0 | 0.01 | 1395.97 | `sand1_prtcls.mat` |
| `teleport/pet/tele_in_boom.pet` | PointEmitter | AlphaBlend | cyan | 0.2 | 0.01 | 10.0 | `zoom_distort_2.mat` |
| `teleport/pet/tele_in_boom.pet` | PointEmitter | AlphaBlend | cyan | 0.3 | 0.01 | 10.0 | `warp_cirlce_3d.mat` |
| `teleport/pet/tele_in_boom.pet` | PointEmitter | AdditiveBlend | cyan | 0.5 | 0.01 | 143.232 | `sphere_cosmic.mat` |
| `teleport/pet/tele_in_boom.pet` | PointEmitter | AlphaBlend | cyan | 0.3 | 0.05 | 26.2238 | `scream.mat` |
| `teleport/pet/tele_out_boom.pet` | PointEmitter | AlphaBlend | cyan | 0.2 | 0.01 | 10.0 | `zoom_distort_2.mat` |
| `teleport/pet/tele_out_boom.pet` | PointEmitter | AlphaBlend | cyan | 0.3 | 0.01 | 10.0 | `warp_cirlce_3d.mat` |
| `teleport/pet/tele_out_boom.pet` | PointEmitter | AdditiveBlend | cyan | 0.5 | 0.01 | 143.232 | `sphere_cosmic.mat` |

#### `minion_phase/` — Minion phase fade-in

| Rig (`.ao`) | default anim | animation events (time → particle) | referenced by |
|---|---|---|---|
| `monster_fadein/monster_fadein.ao` | `once` | once: 0.00s fadein_midline.pet  ♪ once: StasisOpen | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |

| Particle (`.pet`) | emitter | blend | colour | life | emit | pps | texture |
|---|---|---|---|---|---|---|---|
| `monster_fadein/pet/fadein_midline.pet` | PointEmitter | AlphaBlend | cyan | 0.3 | 0.01 | 75.5033 | `zoom_distort_2.mat` |
| `monster_fadein/pet/fadein_midline.pet` | PointEmitter | AlphaBlend | cyan | 0.5 | 0.01 | 10.0 | `warp_cirlce_3d.mat` |
| `monster_fadein/pet/fadein_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.5 | 0.01 | 143.232 | `sphere_cosmic.mat` |
| `monster_fadein/pet/fadein_midline.pet` | PointEmitter | Multiplicitive | cyan | 1.0 | 0.01 | 251.678 | `big_proj_tip.mat` |
| `monster_fadein/pet/fadein_midline.pet` | PointEmitter | Addablend | cyan | 0.5 | 0.01 | 3.6 | `influence_ringwave.mat` |
| `monster_fadein/pet/fadein_midline.pet` | PointEmitter | AlphaTest | cyan | 0.8 | 0.01 | 230.422 | `nuke_Base_add.mat` |
| `monster_fadein/pet/fadein_midline.pet` | PointEmitter | AdditiveBlend | cyan | 1.0 | 0.01 | 10.0 | `mars_ring.mat` |
| `monster_fadein/pet/fadein_midline.pet` | SphereEmitter | AlphaTest | cyan | 2.0 | 0.05 | 1002.37 | `sparks.mat` |

#### `monster_death/` — Boss death

| Rig (`.ao`) | default anim | animation events (time → particle) | referenced by |
|---|---|---|---|
| `monsterdeathaudio.ao` | `animate` | _no particle events_  ♪ animate: Dissolve | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |

| Particle (`.pet`) | emitter | blend | colour | life | emit | pps | texture |
|---|---|---|---|---|---|---|---|
| `pet/frameupper.pet` | PointEmitter | AdditiveBlend | cyan | 0.6 | 0.8 | 38.5906 | `sphere_cosmic.mat` |
| `pet/frameupper.pet` | PointEmitter | AlphaBlend | cyan | 0.3 | 0.8 | 4.63087 | `zoom_distort_2.mat` |
| `pet/frameupper.pet` | LineEmitter | AlphaBlend | cyan | 2.0 | 0.8 | 418.107 | `sand1_prtcls.mat` |
| `pet/frameupper_lite.pet` | PointEmitter | AdditiveBlend | cyan | 0.6 | 0.8 | 29.7847 | `sphere_cosmic.mat` |
| `pet/frameupper_lite.pet` | PointEmitter | AlphaBlend | cyan | 0.3 | 0.8 | 4.63087 | `zoom_distort_2.mat` |
| `pet/frameupper_lite.pet` | LineEmitter | AlphaBlend | cyan | 2.0 | 0.8 | 68.4761 | `sand1_prtcls.mat` |

#### `monster_spawn_direction/` — Spawn direction helper

| Rig (`.ao`) | default anim | animation events (time → particle) | referenced by |
|---|---|---|---|
| `spawndirection.ao` | `once` | once: 0.00s fwdline.pet  ♪ once: SpawnDirection | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |

| Particle (`.pet`) | emitter | blend | colour | life | emit | pps | texture |
|---|---|---|---|---|---|---|---|
| `pet/fwdline.pet` | PointEmitter | AlphaBlend | cyan | 2.0 | 0.2 | 28.4414 | `soulcoasters1.mat` |
| `pet/fwdline.pet` | PointEmitter | AlphaBlend | cyan | 0.3 | 0.01 | 10.0 | `warp_cirlce_3d.mat` |
| `pet/fwdline.pet` | PointEmitter | AlphaBlend | cyan | 0.2 | 0.01 | 10.0 | `zoom_distort_2.mat` |
| `pet/fwdline.pet` | SphereEmitter | AlphaBlend | cyan | 0.55 | 0.1 | 19.3327 | `splash.mat` |

#### `moon/` — Moon / debris emitters

| Rig (`.ao`) | default anim | animation events (time → particle) | referenced by |
|---|---|---|---|
| `moon.ao` | `idle` | idle: 0.00s idle_fwdmidline.pet | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |

| Particle (`.pet`) | emitter | blend | colour | life | emit | pps | texture |
|---|---|---|---|---|---|---|---|
| `pet/idle_fwdmidline.pet` | SphereEmitter | AlphaTest | cyan | 8.0∞ | 1.0 | 33.237 | `small_debris.mat` |

#### `on_act/` — Per-actor-action effects (one folder per animation)

| Rig (`.ao`) | default anim | animation events (time → particle) | referenced by |
|---|---|---|---|
| `cannon_01/ao/rig.ao` | `animate` | animate: 1.00s scream_01.pet; 1.00s scream_02.pet; 1.00s scream_03.pet; 1.00s scream_04.pet; 1.00s scream_05.pet; 1.00s scream_06.pet; 1.00s scream_01.pet; 1.00s scream_02.pet; 1.00s scream_03.pet; 1.00s scream_04.pet; 1.00s scream_05.pet  ♪ animate: CannonOnAct | `thecollector.act [act:SpellAreaOfEffectLightning]` |
| `cannon_super_01/ao/onact_cannon_super.ao` | `animate` | animate: 0.70s sphere_emit.pet; 1.79s impact.pet  ♪ animate: CannonSuperOnAct | `thecollector.act [act:SpellProjectileFire]` |
| `spellcast_projectile_02/ao/rig.ao` | `animate` | animate: 0.33s start.pet; 0.62s end.pet  ♪ animate: SpellcastProjOnAct | `thecollector.act [act:SpellProjectile]` |

| Particle (`.pet`) | emitter | blend | colour | life | emit | pps | texture |
|---|---|---|---|---|---|---|---|
| `cannon_01/pet/muzzle.pet` | PointEmitter | AlphaBlend | cyan | 0.15 | 0.01 | 10.0 | `zoom_distort_2.mat` |
| `cannon_01/pet/muzzle.pet` | PointEmitter | AlphaBlend | cyan | 0.2 | 0.01 | 10.0 | `warp_cirlce_3d.mat` |
| `cannon_01/pet/muzzle.pet` | PointEmitter | AlphaTest | cyan | 0.15 | 0.01 | 1.91591 | `core_explosion.mat` |
| `cannon_01/pet/muzzle.pet` | PointEmitter | AlphaTest | cyan | 0.6 | 0.05 | 246.92 | `sparks.mat` |
| `cannon_01/pet/muzzle.pet` | PointEmitter | AdditiveBlend | cyan | 0.5 | 0.01 | 10.0 | `sphere_shockwave.mat` |
| `cannon_01/pet/muzzle.pet` | PointEmitter | AlphaBlend | cyan | 0.8 | 0.01 | 1458.22 | `channel_smoke_02.mat` |
| `cannon_01/pet/muzzle.pet` | PointEmitter | AlphaTest | cyan | 0.5 | 0.05 | 138.826 | `small_debris.mat` |
| `cannon_01/pet/muzzle.pet` | PointEmitter | AdditiveBlend | cyan | 0.35 | 0.01 | 20.0 | `plated_ring_add.mat` |
| `cannon_01/pet/scream_01.pet` | PointEmitter | AdditiveBlend | cyan | 0.15 | 0.1 | 20.0 | `arrow_ice.mat` |
| `cannon_01/pet/scream_02.pet` | PointEmitter | AdditiveBlend | cyan | 0.15 | 0.6 | 20.0 | `arrow_ice.mat` |
| `cannon_01/pet/scream_03.pet` | PointEmitter | AdditiveBlend | cyan | 0.15 | 0.8 | 20.0 | `arrow_ice.mat` |
| `cannon_01/pet/scream_04.pet` | PointEmitter | AdditiveBlend | cyan | 0.15 | 1.0 | 20.0 | `arrow_ice.mat` |
| `cannon_01/pet/scream_05.pet` | PointEmitter | AdditiveBlend | cyan | 0.15 | 1.0 | 20.0 | `arrow_ice.mat` |
| `cannon_01/pet/scream_06.pet` | PointEmitter | AdditiveBlend | cyan | 0.15 | 1.2 | 14.0611 | `arrow_ice.mat` |
| `cannon_01/pet/spirals.pet` | PointEmitter | AdditiveBlend | cyan | 1.5 | 1.3 | 2.79476 | `air_trail.mat` |
| `cannon_super_01/pet/impact.pet` | PointEmitter | AdditiveBlend | cyan | 2.0 | 0.08 | 45.228 | `air_shockwave.mat` |
| `cannon_super_01/pet/impact.pet` | PointEmitter | AdditiveBlend | cyan | 0.35 | 0.01 | 145.415 | `stroke.mat` |
| `cannon_super_01/pet/impact.pet` | PointEmitter | AlphaBlend | cyan | 0.5 | 0.01 | 11.718 | `caustics.mat` |
| `cannon_super_01/pet/impact.pet` | SphereEmitter | AdditiveBlend | cyan | 1.0 | 0.01 | 6000.0 | `sparks_orbit.mat` |
| `cannon_super_01/pet/sphere_emit.pet` | SphereSurfaceEmitter | AlphaTest | cyan | 0.5 | 0.8 | 51.0917 | `rock_debris.mat` |
| `cannon_super_01/pet/sphere_emit.pet` | PointEmitter | AdditiveBlend | cyan | 0.35 | 1.1 | 18.69 | `stroke.mat` |
| `fly_up_01/pet/poof_grdcircle.pet` | CircleEmitter | AlphaBlend | cyan | 1.0 | 0.1 | 969.138 | `smoke_2X2.mat` |
| `fly_up_01/pet/poof_grdcircle.pet` | PointEmitter | AlphaBlend | cyan | 0.3 | 0.01 | 10.0 | `warp_cirlce_3d.mat` |
| `flying_spellcast_aoe_01/pet/burst_release.pet` | PointEmitter | AlphaBlend | cyan | 0.2 | 0.01 | 10.0 | `zoom_distort_2.mat` |
| `flying_spellcast_aoe_01/pet/burst_release.pet` | PointEmitter | AlphaBlend | cyan | 0.3 | 0.01 | 10.0 | `warp_cirlce_3d.mat` |
| `flying_spellcast_aoe_01/pet/burst_release.pet` | PointEmitter | AdditiveBlend | cyan | 0.5 | 0.01 | 143.232 | `sphere_cosmic.mat` |
| `flying_spellcast_aoe_01/pet/burst_release.pet` | PointEmitter | AlphaBlend | cyan | 0.3 | 0.05 | 26.2238 | `scream.mat` |
| `flying_spellcast_aoe_01/pet/burst_release.pet` | SphereSurfaceEmitter | AlphaTest | cyan | 2.0 | 0.05 | 1080.54 | `sparks.mat` |
| `flying_spellcast_aoe_01/pet/burst_release.pet` | PointEmitter | Multiplicitive | cyan | 1.25 | 0.01 | 500.0 | `big_proj_tip.mat` |
| `flying_spellcast_aoe_01/pet/suck_in.pet` | PointEmitter | AlphaBlend | cyan | 0.5 | 0.01 | 10.0 | `zoom_distort_2.mat` |
| `flying_spellcast_aoe_01/pet/suck_in.pet` | PointEmitter | AlphaBlend | cyan | 0.5 | 0.01 | 10.0 | `warp_cirlce_3d.mat` |
| `flying_spellcast_aoe_01/pet/suck_in.pet` | PointEmitter | AdditiveBlend | cyan | 0.75 | 0.01 | 143.232 | `sphere_cosmic.mat` |
| `flying_spellcast_aoe_01/pet/suck_in.pet` | PointEmitter | Multiplicitive | cyan | 0.75 | 0.01 | 500.0 | `big_proj_tip.mat` |
| `flying_spellcast_aoe_01/pet/suck_in.pet` | PointEmitter | AlphaBlend | cyan | 0.6 | 0.01 | 3.6 | `influence_ringwave.mat` |
| `flying_spellcast_projectile_01/pet/bu_palmfx.pet` | PointEmitter | AdditiveBlend | cyan | 0.5 | 1.5 | 30.2806 | `sphere_cosmic.mat` |
| `flying_spellcast_projectile_01/pet/bu_palmfx.pet` | PointEmitter | Multiplicitive | cyan | 0.5 | 1.5 | 30.2806 | `big_proj_tip.mat` |
| `flying_spellcast_projectile_01/pet/bu_palmfx.pet` | PointEmitter | AlphaBlend | cyan | 0.5 | 1.5 | 4.16107 | `zoom_distort_2.mat` |
| `flying_spellcast_projectile_01/pet/shoot.pet` | LineEmitter | AlphaBlend | cyan | 0.2 | 0.01 | 10.0 | `zoom_distort_2.mat` |
| `flying_spellcast_projectile_01/pet/shoot.pet` | LineEmitter | AdditiveBlend | cyan | 0.2 | 0.01 | 122.257 | `flare_sparks.mat` |
| `flying_spellcast_projectile_01/pet/shoot.pet` | LineEmitter | Multiplicitive | cyan | 0.5 | 0.01 | 12.7798 | `open_orb_bg.mat` |
| `flying_spellcast_projectile_01/pet/shoot.pet` | LineEmitter | AlphaBlend | cyan | 0.65 | 0.01 | 235.663 | `cosmic_splash.mat` |
| `flying_spellcast_projectile_01/pet/suck_in.pet` | PointEmitter | AlphaBlend | cyan | 0.5 | 0.01 | 10.0 | `zoom_distort_2.mat` |
| `flying_spellcast_projectile_01/pet/suck_in.pet` | PointEmitter | AdditiveBlend | cyan | 0.6 | 1.0 | 4.97817 | `sphere_cosmic.mat` |
| `flying_spellcast_projectile_01/pet/suck_in.pet` | PointEmitter | Multiplicitive | cyan | 0.75 | 0.01 | 500.0 | `big_proj_tip.mat` |
| `flying_spellcast_projectile_01/pet/suck_in.pet` | PointEmitter | AlphaBlend | cyan | 1.05 | 0.01 | 3.6 | `influence_ringwave.mat` |
| `flying_spellcast_projectile_01/pet/suck_in.pet` | SphereSurfaceEmitter | AlphaTest | cyan | 1.0 | 0.5 | 122.681 | `sparks.mat` |
| `memory_channel_angry_01/pet/forehead_to_grdmidpt.pet` | PointEmitter | AlphaBlend | cyan | 0.3∞ | 0.01 | 6.6443 | `core_beamage.mat` |
| `memory_channel_angry_01/pet/forehead_to_grdmidpt.pet` | PointEmitter | AdditiveBlend | cyan | 0.3∞ | 0.5 | 6.6443 | `lens_flare.mat` |
| `memory_channel_angry_01/pet/forehead_to_grdmidpt.pet` | LineEmitter | AlphaTest | cyan | 0.4∞ | 0.01 | 15.416 | `lightning2.mat` |
| `memory_channel_angry_01/pet/grdmidpt_to_forehead.pet` | PointEmitter | AdditiveBlend | cyan | 0.3∞ | 0.5 | 6.6443 | `lens_flare.mat` |
| `memory_channel_angry_01/pet/grdmidpt_to_forehead.pet` | PointEmitter | AlphaTest | cyan | 1.5∞ | 0.2 | 26.5896 | `sparks.mat` |
| `memory_channel_angry_01/pet/grdmidpt_to_forehead.pet` | PointEmitter | AlphaBlend | cyan | 0.15∞ | 0.01 | 6.06936 | `zoom_distort_2.mat` |
| `memory_channel_angry_01/pet/grdmidpt_to_forehead.pet` | PointEmitter | AlphaBlend | cyan | 1.0∞ | 0.01 | 11.5607 | `burnt_grd.mat` |
| `memory_channel_angry_01/pet/orb_large_to_foreheadpt.pet` | PointEmitter | AlphaTest | cyan | 1.0∞ | 0.01 | 3.62416 | `energydots_core.mat` |
| `memory_channel_angry_01/pet/orb_large_to_foreheadpt.pet` | LineEmitter | AdditiveBlend | cyan | 0.8∞ | 0.1 | 28.4637 | `fire_bits_2X2.mat` |
| `memory_channel_angry_01/pet/orb_large_to_foreheadpt.pet` | PointEmitter | AlphaBlend | cyan | 0.15∞ | 0.01 | 6.06936 | `zoom_distort_2.mat` |
| `memory_channel_angry_01/pet/orb_large_to_foreheadpt.pet` | PointEmitter | AlphaBlend | cyan | 1.0∞ | 0.5 | 11.6014 | `space_floor.mat` |
| `memory_channel_angry_01/pet/orb_large_to_foreheadpt.pet` | PointEmitter | AdditiveBlend | cyan | 0.3∞ | 0.5 | 4.89933 | `lens_flare.mat` |
| `memory_channel_angry_01/pet/orb_large_to_foreheadpt.pet` | PointEmitter | AlphaTest | cyan | 0.5∞ | 0.01 | 7.34765 | `energy_scroll.mat` |
| `memory_channel_angry_01/pet/orb_large_to_foreheadpt.pet` | PointEmitter | AlphaBlend | cyan | 0.3∞ | 0.01 | 10.0 | `core_beamage.mat` |
| `memory_channel_angry_01/pet/orb_small_to_foreheadpt.pet` | PointEmitter | AlphaTest | cyan | 1.0∞ | 0.01 | 4.2953 | `energydots_core.mat` |
| `memory_channel_angry_01/pet/orb_small_to_foreheadpt.pet` | LineEmitter | AdditiveBlend | cyan | 0.5∞ | 0.1 | 43.368 | `fire_bits_2X2.mat` |
| `memory_channel_angry_01/pet/orb_small_to_foreheadpt.pet` | PointEmitter | AlphaBlend | cyan | 0.15∞ | 0.01 | 6.06936 | `zoom_distort_2.mat` |
| `memory_channel_angry_01/pet/orb_small_to_foreheadpt.pet` | PointEmitter | AlphaBlend | cyan | 0.3∞ | 0.01 | 10.0 | `core_beamage.mat` |
| `memory_channel_chill_01/pet/forehead_to_head_jntbnd.pet` | PointEmitter | AlphaBlend | cyan | 0.15∞ | 0.01 | 6.06936 | `zoom_distort_2.mat` |
| `memory_channel_chill_01/pet/idle_palmfx.pet` | PointEmitter | AdditiveBlend | cyan | 0.5∞ | 1.5 | 30.2806 | `sphere_cosmic.mat` |
| `memory_channel_chill_01/pet/idle_palmfx.pet` | PointEmitter | Multiplicitive | cyan | 0.5∞ | 1.5 | 30.2806 | `big_proj_tip.mat` |
| `memory_channel_chill_01/pet/idle_palmfx.pet` | PointEmitter | AlphaBlend | cyan | 0.5∞ | 1.5 | 4.16107 | `zoom_distort_2.mat` |
| `memory_channel_chill_01/pet/orb_large_to_foreheadpt.pet` | PointEmitter | AlphaTest | cyan | 1.0∞ | 0.01 | 3.62416 | `energydots_core.mat` |
| `memory_channel_chill_01/pet/orb_large_to_foreheadpt.pet` | LineEmitter | AdditiveBlend | cyan | 0.8∞ | 0.1 | 28.4637 | `fire_bits_2X2.mat` |
| `memory_channel_chill_01/pet/orb_large_to_foreheadpt.pet` | PointEmitter | AlphaBlend | cyan | 0.15∞ | 0.01 | 6.06936 | `zoom_distort_2.mat` |
| `memory_channel_chill_01/pet/orb_large_to_foreheadpt.pet` | PointEmitter | AlphaBlend | cyan | 1.0∞ | 0.5 | 11.6014 | `space_floor.mat` |
| `memory_channel_chill_01/pet/orb_large_to_foreheadpt.pet` | PointEmitter | AdditiveBlend | cyan | 0.3∞ | 0.5 | 4.89933 | `lens_flare.mat` |
| `memory_channel_chill_01/pet/orb_large_to_foreheadpt.pet` | PointEmitter | AlphaTest | cyan | 0.5∞ | 0.01 | 7.34765 | `energy_scroll.mat` |
| `memory_channel_chill_01/pet/orb_large_to_foreheadpt.pet` | PointEmitter | AlphaBlend | cyan | 0.3∞ | 0.01 | 10.0 | `core_beamage.mat` |
| `memory_chill_to_angry_01/pet/burst_release.pet` | PointEmitter | AlphaBlend | cyan | 0.45 | 0.01 | 143.064 | `scream.mat` |
| `memory_chill_to_angry_01/pet/burst_release.pet` | PointEmitter | AlphaBlend | cyan | 0.35 | 0.01 | 10.0 | `warp_cirlce_3d.mat` |
| `memory_chill_to_angry_01/pet/burst_release.pet` | PointEmitter | AdditiveBlend | cyan | 0.3 | 0.01 | 92.4855 | `sphere_shockwave.mat` |
| `memory_chill_to_angry_01/pet/suck_in.pet` | PointEmitter | AlphaBlend | cyan | 0.5 | 0.01 | 10.0 | `zoom_distort_2.mat` |
| `memory_chill_to_angry_01/pet/suck_in.pet` | PointEmitter | AlphaBlend | cyan | 0.5 | 0.01 | 10.0 | `warp_cirlce_3d.mat` |
| `memory_chill_to_angry_01/pet/suck_in.pet` | PointEmitter | AdditiveBlend | cyan | 0.75 | 0.01 | 143.232 | `sphere_cosmic.mat` |
| `memory_chill_to_angry_01/pet/suck_in.pet` | PointEmitter | Multiplicitive | cyan | 0.75 | 0.01 | 500.0 | `big_proj_tip.mat` |
| `memory_chill_to_angry_01/pet/suck_in.pet` | PointEmitter | AlphaBlend | cyan | 0.5 | 0.01 | 3.6 | `influence_ringwave.mat` |
| `memory_start_01/activate_orb_pulse.pet` | PointEmitter | AlphaBlend | cyan | 0.4 | 0.01 | 10.0 | `warp_cirlce_3d.mat` |
| `memory_start_01/activate_orb_pulse.pet` | PointEmitter | AdditiveBlend | cyan | 0.45 | 0.01 | 248.157 | `sphere_cosmic.mat` |
| `memory_start_01/activate_orb_pulse.pet` | PointEmitter | AdditiveBlend | cyan | 0.5 | 0.01 | 10.0 | `orb_flare.mat` |
| `memory_start_01/pet/bu_palmfx.pet` | PointEmitter | AdditiveBlend | cyan | 0.5 | 1.5 | 30.2806 | `sphere_cosmic.mat` |
| `memory_start_01/pet/bu_palmfx.pet` | PointEmitter | Multiplicitive | cyan | 0.5 | 1.5 | 30.2806 | `big_proj_tip.mat` |
| `memory_start_01/pet/bu_palmfx.pet` | PointEmitter | AlphaBlend | cyan | 0.5 | 1.5 | 4.16107 | `zoom_distort_2.mat` |
| `memory_start_01/pet/bu_palmfx2.pet` | PointEmitter | AdditiveBlend | cyan | 0.5 | 5.5 | 30.2806 | `sphere_cosmic.mat` |
| `memory_start_01/pet/bu_palmfx2.pet` | PointEmitter | Multiplicitive | cyan | 0.5 | 5.5 | 30.2806 | `big_proj_tip.mat` |
| `memory_start_01/pet/bu_palmfx2.pet` | PointEmitter | AlphaBlend | cyan | 0.5 | 5.5 | 4.16107 | `zoom_distort_2.mat` |
| `spellcast_projectile_01/impact_midline.pet` | PointEmitter | AlphaBlend | cyan | 0.15 | 0.01 | 10.0 | `zoom_distort_2.mat` |
| `spellcast_projectile_01/impact_midline.pet` | PointEmitter | AlphaTest | cyan | 0.15 | 0.01 | 1.91591 | `purple_grad_core.mat` |
| `spellcast_projectile_01/impact_midline.pet` | PointEmitter | AlphaTest | cyan | 0.6 | 0.05 | 698.322 | `sparks.mat` |
| `spellcast_projectile_01/impact_midline.pet` | PointEmitter | AlphaTest | cyan | 0.15 | 0.01 | 2806.12 | `purple_explode.mat` |
| `spellcast_projectile_01/impact_midline.pet` | PointEmitter | AdditiveBlend | cyan | 0.12 | 0.01 | 300.0 | `lightning_sphere02.mat` |
| `spellcast_projectile_01/orb.pet` | LineEmitter | AlphaBlend | cyan | 0.15 | 0.6 | 12.6638 | `black_trail.mat` |
| `spellcast_projectile_01/orb.pet` | PointEmitter | AlphaBlend | cyan | 0.3 | 0.6 | 20.0 | `cloud_noise02.mat` |
| `spellcast_projectile_01/orb.pet` | PointEmitter | AdditiveBlend | cyan | 0.2 | 0.6 | 11.3537 | `blue_lens_flare_fire.mat` |
| `spellcast_projectile_01/orb.pet` | PointEmitter | AdditiveBlend | cyan | 0.35 | 0.65 | 20.0 | `plated_ring_add.mat` |
| `spellcast_projectile_01/orb.pet` | PointEmitter | AdditiveBlend | cyan | 0.12 | 0.6 | 20.0 | `lightning_sphere02.mat` |
| `spellcast_projectile_01/orb_01.pet` | LineEmitter | AlphaBlend | cyan | 0.15 | 0.3 | 12.6638 | `black_trail.mat` |
| `spellcast_projectile_01/orb_01.pet` | PointEmitter | AlphaBlend | cyan | 0.3 | 0.6 | 20.0 | `cloud_noise02.mat` |
| `spellcast_projectile_01/orb_01.pet` | PointEmitter | AdditiveBlend | cyan | 0.2 | 0.3 | 11.3537 | `blue_lens_flare_fire.mat` |
| `spellcast_projectile_01/orb_01.pet` | PointEmitter | AdditiveBlend | cyan | 0.35 | 0.3 | 20.0 | `plated_ring_add.mat` |
| `spellcast_projectile_01/orb_01.pet` | PointEmitter | AdditiveBlend | cyan | 0.12 | 0.6 | 20.0 | `lightning_sphere02.mat` |
| `spellcast_projectile_02/pet/end.pet` | PointEmitter | AlphaTest | cyan | 0.15 | 0.01 | 2806.12 | `purple_explode.mat` |
| `spellcast_projectile_02/pet/end.pet` | PointEmitter | AlphaTest | cyan | 0.35 | 0.05 | 698.322 | `sparks.mat` |
| `spellcast_projectile_02/pet/start.pet` | PointEmitter | AlphaTest | cyan | 0.5 | 0.01 | 300.0 | `nuke_Base_purple.mat` |
| `spellcast_projectile_02/pet/start.pet` | PointEmitter | AlphaBlend | cyan | 0.6 | 0.3 | 49.7817 | `cloud_noise02.mat` |
| `spellcast_projectile_02/pet/start.pet` | PointEmitter | AdditiveBlend | cyan | 0.12 | 0.6 | 20.0 | `lightning_sphere02.mat` |
| `spellcast_projectile_02/pet/start.pet` | PointEmitter | AdditiveBlend | cyan | 0.2 | 0.3 | 11.3537 | `blue_lens_flare_fire.mat` |

#### `on_hit/` — On-hit effect

| Rig (`.ao`) | default anim | animation events (time → particle) | referenced by |
|---|---|---|---|
| `ao/rig.ao` | `animate` | animate: 0.00s dir_hit.pet  ♪ animate: Blast | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |

| Particle (`.pet`) | emitter | blend | colour | life | emit | pps | texture |
|---|---|---|---|---|---|---|---|
| `pet/dir_hit.pet` | PointEmitter | AlphaBlend | cyan | 0.25 | 0.01 | 702.183 | `energy_streak.mat` |
| `pet/dir_hit.pet` | PointEmitter | Addablend | cyan | 0.5 | 0.01 | 476.856 | `coreWave.mat` |
| `pet/dir_hit.pet` | PointEmitter | AdditiveBlend | cyan | 0.15 | 0.01 | 268.559 | `intimidatingFlare_5x5.mat` |
| `pet/dir_hit.pet` | PointEmitter | AlphaTestNoGI | cyan | 1.0 | 0.01 | 1513.1 | `sparkling.mat` |
| `pet/dir_hit.pet` | PointEmitter | AlphaBlend | cyan | 0.1 | 0.01 | 10.0 | `caustics_weak.mat` |
| `pet/dir_hit.pet` | PointEmitter | AlphaBlend | cyan | 0.6 | 0.01 | 16.6459 | `scream.mat` |
| `pet/dir_hit.pet` | PointEmitter | AlphaTest | cyan | 0.15 | 0.01 | 609.17 | `azure_impact.mat` |

#### `platform_epk/` — Arena platform corruption

#### `rotating_fbb/` — Rotating floating brain-ball orbs + beams

| Rig (`.ao`) | default anim | animation events (time → particle) | referenced by |
|---|---|---|---|
| `orb.ao` | `appear` | appear: 0.00s start.pet / idle: 0.00s idle_big_orbfx.pet  ♪ appear: Appear / disappear: Disappear / idle: OrbIdle.loop.ogg | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `orb_beams.ao` | `start` | loop: 0.00s loop_start_end.pet; 0.00s loop_end_start.pet / start: 0.00s start_start_end.pet; 0.00s start_start_end.pet; 0.25s loop_start_end.pet  ♪ loop: Beam.loop.ogg / start: Start | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |
| `orb_outer_ring.ao` | `appear` | idle: 0.00s idle_big_orbfx.pet  ♪ appear: Appear / disappear: Disappear / idle: OrbIdle.loop.ogg | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |

| Particle (`.pet`) | emitter | blend | colour | life | emit | pps | texture |
|---|---|---|---|---|---|---|---|
| `pet/orb/idle_big_orbfx.pet` | PointEmitter | AdditiveBlend | cyan | 3.0∞ | 0.01 | 1.46853 | `sphere_cosmic.mat` |
| `pet/orb/start.pet` | PointEmitter | AlphaBlend | cyan | 0.4 | 0.01 | 10.0 | `warp_cirlce_3d.mat` |
| `pet/orb/start.pet` | PointEmitter | AdditiveBlend | cyan | 0.5 | 0.01 | 74.801 | `lens_flare.mat` |
| `pet/orb/start.pet` | PointEmitter | AlphaBlend | cyan | 0.2 | 0.01 | 10.0 | `zoom_distort_2.mat` |
| `pet/orb/start.pet` | PointEmitter | AdditiveBlend | cyan | 0.5 | 0.01 | 3.23144 | `patternL_1_1_plexus.mat` |
| `pet/orb/start.pet` | PointEmitter | AlphaBlend | cyan | 0.45 | 0.01 | 315.436 | `black_trail.mat` |
| `pet/orb_beams/loop_end_start.pet` | PointEmitter | AdditiveBlend | cyan | 1.0∞ | 1.0 | 3.15436 | `core_beam.mat` |
| `pet/orb_beams/loop_end_start.pet` | LineEmitter | AlphaTest | cyan | 0.4∞ | 0.05 | 212.911 | `sparks.mat` |
| `pet/orb_beams/loop_end_start.pet` | PointEmitter | AlphaBlend | cyan | 1.0∞ | 1.0 | 7.04698 | `space_floor.mat` |
| `pet/orb_beams/loop_end_start.pet` | PointEmitter | AlphaBlend | cyan | 0.5∞ | 1.0 | 7.04698 | `poison_shimmer.mat` |
| `pet/orb_beams/loop_end_start.pet` | PointEmitter | AdditiveBlend | cyan | 0.3∞ | 1.0 | 11.6661 | `lens_flare.mat` |
| `pet/orb_beams/loop_end_start.pet` | PointEmitter | AdditiveBlend | cyan | 1.0∞ | 1.0 | 20.0 | `shockwave.mat` |
| `pet/orb_beams/loop_end_start.pet` | PointEmitter | AlphaBlend | cyan | 0.3∞ | 1.0 | 5.43624 | `splash.mat` |
| `pet/orb_beams/loop_end_start.pet` | PointEmitter | AdditiveBlend | cyan | 3.0∞ | 1.0 | 7.65217 | `shimmer.mat` |
| `pet/orb_beams/loop_start_end.pet` | PointEmitter | Multiplicitive | cyan | 1.0∞ | 1.0 | 1.47651 | `mid_beam.mat` |
| `pet/orb_beams/loop_start_end.pet` | PointEmitter | AdditiveBlend | cyan | 1.0∞ | 0.5 | 4.42953 | `mid_beam.mat` |
| `pet/orb_beams/loop_start_end.pet` | PointEmitter | AdditiveBlend | cyan | 1.0∞ | 1.0 | 3.15436 | `core_beam.mat` |
| `pet/orb_beams/loop_start_end.pet` | LineEmitter | AlphaTest | cyan | 0.4∞ | 0.05 | 212.911 | `sparks.mat` |
| `pet/orb_beams/loop_start_end.pet` | PointEmitter | AlphaBlend | cyan | 1.0∞ | 1.0 | 7.04698 | `space_floor.mat` |
| `pet/orb_beams/loop_start_end.pet` | PointEmitter | AlphaBlend | cyan | 0.5∞ | 1.0 | 7.04698 | `poison_shimmer.mat` |
| `pet/orb_beams/loop_start_end.pet` | PointEmitter | AdditiveBlend | cyan | 0.3∞ | 1.0 | 11.6661 | `lens_flare.mat` |
| `pet/orb_beams/loop_start_end.pet` | PointEmitter | AdditiveBlend | cyan | 1.0∞ | 1.0 | 4.97817 | `energy_beam.mat` |
| `pet/orb_beams/loop_start_end.pet` | PointEmitter | AlphaTest | cyan | 1.0∞ | 1.0 | 4.97817 | `energy_beam_multi.mat` |
| `pet/orb_beams/loop_start_end.pet` | PointEmitter | AdditiveBlend | cyan | 1.0∞ | 1.0 | 20.0 | `shockwave.mat` |
| `pet/orb_beams/loop_start_end.pet` | PointEmitter | AlphaBlend | cyan | 0.3∞ | 1.0 | 5.43624 | `splash.mat` |
| `pet/orb_beams/loop_start_end.pet` | PointEmitter | AdditiveBlend | cyan | 3.0∞ | 1.0 | 7.65217 | `shimmer.mat` |
| `pet/orb_beams/loop_start_end.pet` | PointEmitter | AdditiveBlend | cyan | 0.6∞ | 0.3 | 6.11354 | `sphere_web.mat` |
| `pet/orb_beams/loop_start_end.pet` | PointEmitter | AdditiveBlend | cyan | 2.0∞ | 1.0 | 2.79476 | `air_trail.mat` |
| `pet/orb_beams/loop_start_end.pet` | PointEmitter | AdditiveBlend | cyan | 1.0∞ | 1.0 | 3.23144 | `patternL_1_1_plexus.mat` |
| `pet/orb_beams/start_start_end.pet` | PointEmitter | AlphaBlend | cyan | 0.2 | 0.01 | 10.0 | `warp_cirlce_3d.mat` |
| `pet/orb_beams/start_start_end.pet` | PointEmitter | AdditiveBlend | cyan | 0.5 | 0.01 | 260.067 | `lens_flare.mat` |
| `pet/orb_beams/start_start_end.pet` | PointEmitter | AlphaBlend | cyan | 0.15 | 0.01 | 10.0 | `zoom_distort_2.mat` |
| `pet/orb_beams/start_start_end.pet` | PointEmitter | AlphaBlend | cyan | 0.5 | 0.01 | 26.2238 | `scream.mat` |
| `pet/orb_outer_ring/idle_big_orbfx.pet` | PointEmitter | AdditiveBlend | cyan | 3.0∞ | 0.01 | 1.46853 | `sphere_cosmic.mat` |

#### `spellcast_aoe_01/` — Chaos AoE spellcast

| Rig (`.ao`) | default anim | animation events (time → particle) | referenced by |
|---|---|---|---|
| `aoe.ao` | `once` | once: 1.87s boom_grdup.pet; 1.97s explode_cy.pet  ♪ once: Signal, Start, Signal, Signal, Signal, Signal, Signal, Signal, Signal, Signal, Signal, Explode | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |

| Particle (`.pet`) | emitter | blend | colour | life | emit | pps | texture |
|---|---|---|---|---|---|---|---|
| `pet/beam_up.pet` | PointEmitter | AdditiveBlend | cyan | 0.7 | 0.01 | 273.121 | `beam_up.mat` |
| `pet/beam_up.pet` | PointEmitter | AdditiveBlend | cyan | 0.7 | 0.01 | 339.22 | `beam_up2.mat` |
| `pet/boom_grdup.pet` | PointEmitter | AlphaBlend | cyan | 0.3 | 0.01 | 10.0 | `warp_cirlce_3d.mat` |
| `pet/boom_grdup.pet` | PointEmitter | AdditiveBlend | cyan | 1.3 | 0.01 | 10.0 | `mars_ring.mat` |
| `pet/boom_grdup.pet` | PointEmitter | AlphaTest | cyan | 0.25 | 0.01 | 1.91591 | `open_grad_core.mat` |
| `pet/boom_grdup.pet` | PointEmitter | AlphaBlend | cyan | 0.3 | 0.01 | 10.0 | `zoom_distort_2.mat` |
| `pet/boom_grdup.pet` | PointEmitter | AdditiveBlend | cyan | 0.35 | 0.01 | 122.257 | `flare_sparks.mat` |
| `pet/boom_grdup.pet` | PointEmitter | AdditiveBlend | cyan | 0.2 | 0.01 | 1.91591 | `core_flare.mat` |
| `pet/boom_grdup.pet` | PointEmitter | AdditiveBlend | cyan | 0.5 | 0.01 | 200.0 | `sphere_cosmic.mat` |
| `pet/boom_grdup.pet` | SphereSurfaceEmitter | AlphaTest | cyan | 1.75 | 0.05 | 1678.32 | `sparks.mat` |
| `pet/boom_grdup.pet` | PointEmitter | AlphaTest | cyan | 0.65 | 0.01 | 361.998 | `cosmic_splash.mat` |
| `pet/boom_grdup.pet` | PointEmitter | AlphaBlend | cyan | 1.5 | 0.01 | 119.122 | `multi_wave02.mat` |
| `pet/boom_grdup.pet` | PointEmitter | AlphaBlend | cyan | 1.0 | 0.01 | 10.0 | `nova_aoe_water.mat` |
| `pet/boom_grdup.pet` | PointEmitter | AdditiveBlend | cyan | 0.2 | 0.01 | 410.922 | `lightup.mat` |
| `pet/boom_grdup.pet` | PointEmitter | AlphaTest | cyan | 0.6 | 0.01 | 10.0 | `cellNoise.mat` |
| `pet/boom_grdup.pet` | PointEmitter | AdditiveBlend | cyan | 0.15 | 0.01 | 10.0 | `energy_tube.mat` |
| `pet/boom_grdup.pet` | PointEmitter | AdditiveBlend | cyan | 1.54 | 0.08 | 20.0 | `air_shockwave.mat` |
| `pet/boom_grdup.pet` | PointEmitter | AlphaTest | cyan | 1.0 | 0.01 | 600.0 | `nuke_Base_purple.mat` |
| `pet/boom_grdup.pet` | PointEmitter | AdditiveBlend | cyan | 1.5 | 0.01 | 300.0 | `scream.mat` |
| `pet/explode_cy.pet` | CylinderEmitter | AlphaTest | cyan | 3.0 | 0.05 | 600.844 | `sparks.mat` |
| `pet/explode_cy.pet` | CylinderEmitter | AdditiveBlend | cyan | 1.8 | 0.01 | 2056.77 | `blue_star_twinkle.mat` |
| `pet/explode_cy.pet` | CylinderEmitter | AlphaTest | cyan | 2.0 | 0.01 | 3000.0 | `gold_pieces.mat` |
| `pet/grdup.pet` | PointEmitter | AlphaBlend | cyan | 0.9 | 0.01 | 1.4094 | `circle_ring.mat` |
| `pet/grdup.pet` | PointEmitter | AdditiveBlend | cyan | 1.0 | 0.01 | 1.87919 | `circle_ring.mat` |
| `pet/start_celestial.pet` | PointEmitter | AlphaBlend | cyan | 1.0∞ | 1.0 | 10.0 | `` |

#### `stasis_pod/` — Stasis pod

| Rig (`.ao`) | default anim | animation events (time → particle) | referenced by |
|---|---|---|---|
| `stasis_pod.ao` | `idle_stasis` | fadeout: 0.00s fadeout_bckline.pet; 0.00s fadeout_cylAxis.pet; 0.47s fadeout_bckcylAxis.pet / idle_stasis: 0.00s idle_stasis_midline.pet  ♪ fadeout: StasisOpen / idle_stasis: Stasis.loop.ogg | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |

| Particle (`.pet`) | emitter | blend | colour | life | emit | pps | texture |
|---|---|---|---|---|---|---|---|
| `pet/stasis_pod/fadeout_bckcylaxis.pet` | CylinderAxisEmitter | AlphaBlend | cyan | 1.0 | 0.98 | 46.2428 | `long_line_dust.mat` |
| `pet/stasis_pod/fadeout_bckcylaxis.pet` | CylinderAxisEmitter | AlphaTest | cyan | 1.75 | 1.0 | 150.505 | `sparks.mat` |
| `pet/stasis_pod/fadeout_bckcylaxis.pet` | CylinderAxisEmitter | AlphaTest | cyan | 1.75 | 1.0 | 150.505 | `sparks.mat` |
| `pet/stasis_pod/fadeout_bckline.pet` | LineEmitter | AlphaTest | cyan | 0.75 | 1.5 | 12.3699 | `sphere_shockwave.mat` |
| `pet/stasis_pod/fadeout_cylaxis.pet` | CylinderAxisEmitter | AlphaBlend | cyan | 0.85 | 0.1 | 183.612 | `scream_wisp.mat` |
| `pet/stasis_pod/fadeout_cylaxis.pet` | CylinderAxisEmitter | AlphaBlend | cyan | 0.85 | 1.0 | 40.7332 | `wisp_smoke_boss.mat` |
| `pet/stasis_pod/fadeout_cylaxis.pet` | CylinderAxisEmitter | AlphaBlend | cyan | 0.5 | 1.0 | 43.3526 | `long_line_dust.mat` |
| `pet/stasis_pod/fadeout_cylaxis.pet` | CylinderAxisEmitter | AlphaTest | cyan | 1.75 | 1.0 | 71.3376 | `sparks.mat` |
| `pet/stasis_pod/fadeout_cylaxis.pet` | CylinderAxisEmitter | AlphaTest | cyan | 1.75 | 1.0 | 70.0327 | `sparks.mat` |
| `pet/stasis_pod/idle_stasis_midline.pet` | PointEmitter | AlphaTest | cyan | 1.0∞ | 0.01 | 5.7485 | `sphere_shockwave.mat` |
| `pet/stasis_pod/idle_stasis_midline.pet` | PointEmitter | Multiplicitive | cyan | 0.5∞ | 0.01 | 12.7798 | `open_orb_bg.mat` |
| `pet/stasis_pod/idle_stasis_midline.pet` | PointEmitter | AdditiveBlend | cyan | 3.0∞ | 0.01 | 1.46853 | `sphere_cosmic.mat` |
| `pet/stasis_pod/idle_stasis_midline.pet` | SphereEmitter | AlphaTest | cyan | 1.75∞ | 0.05 | 299.281 | `sparks.mat` |
| `pet/stasis_pod/idle_stasis_midline.pet` | SphereEmitter | AlphaTest | cyan | 1.75∞ | 0.05 | 75.3435 | `sparks.mat` |
| `pet/stasis_pod/idle_stasis_midline.pet` | PointEmitter | AdditiveBlend | cyan | 2.0∞ | 1.0 | 1.74497 | `back_bloom.mat` |

#### `start_fight_01/` — Fight start / emerge

| Rig (`.ao`) | default anim | animation events (time → particle) | referenced by |
|---|---|---|---|
| `rig.ao` | `animate` | _no particle events_  ♪ animate: FightStart | `thecollector.act [act:Emerge]` |

#### `sun/` — Sun / arena light

| Rig (`.ao`) | default anim | animation events (time → particle) | referenced by |
|---|---|---|---|
| `sun.ao` | `idle` | idle: 0.00s idle_fwdmidline.pet | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |

| Particle (`.pet`) | emitter | blend | colour | life | emit | pps | texture |
|---|---|---|---|---|---|---|---|
| `pet/idle_fwdmidline.pet` | PointEmitter | AdditiveBlend | cyan | 1.0∞ | 0.01 | 487.628 | `pulses.mat` |
| `pet/idle_fwdmidline.pet` | SphereSurfaceEmitter | AdditiveBlend | cyan | 1.0∞ | 0.01 | 291.244 | `supercaustics_gradient.mat` |

#### `volatile_pulse/` — Volatile pulse

| Rig (`.ao`) | default anim | animation events (time → particle) | referenced by |
|---|---|---|---|
| `ao/rig.ao` | `animate` | animate: 0.00s ptEmit.pet; 0.00s sphere.pet  ♪ animate: VolatilePulse | _instanced from an `.epk`; no direct `.ot`/`.act`/`.ao` reference in the extracted set_ |

| Particle (`.pet`) | emitter | blend | colour | life | emit | pps | texture |
|---|---|---|---|---|---|---|---|
| `pet/ptemit.pet` | PointEmitter | AdditiveBlend | cyan | 1.54 | 0.08 | 10.3057 | `air_shockwave.mat` |
| `pet/ptemit.pet` | PointEmitter | AlphaBlend | cyan | 0.6 | 0.01 | 10.0 | `nova_aoe_water.mat` |
| `pet/ptemit.pet` | PointEmitter | AlphaBlend | cyan | 0.6 | 0.01 | 3.6 | `influence_ringwave.mat` |
| `pet/ptemit.pet` | PointEmitter | AlphaBlend | cyan | 0.5 | 0.01 | 11.718 | `caustics.mat` |
| `pet/ptemit.pet` | PointEmitter | AlphaTest | cyan | 0.6 | 0.01 | 344.132 | `hires_shockwave.mat` |
| `pet/sphere.pet` | SphereSurfaceEmitter | AlphaTest | cyan | 2.0 | 0.05 | 1080.54 | `sparks.mat` |

### 5.3 Shader graphs used by the Maven `.mat` files

| shader graph | `.mat` files |
|---|---|
| `DarkenTex.fxgraph` | 17 |
| `ChangeMat.fxgraph` | 15 |
| `ForceAdditive.fxgraph` | 11 |
| `Ambient.fxgraph` | 10 |
| `AlphaTestOperation.fxgraph` | 9 |
| `ScaleMoveUV.fxgraph` | 9 |
| `expand.fxgraph` | 9 |
| `DisableLighting.fxgraph` | 8 |
| `AddGrittyness_Emissive.fxgraph` | 7 |
| `cosmic_fade.fxgraph` | 5 |
| `FadeCenter.fxgraph` | 4 |
| `FadeEdgesTopDown.fxgraph` | 3 |
| `FresnelFadeCenter.fxgraph` | 3 |
| `FresnelGlow_Flash.fxgraph` | 3 |
| `Sphere_Mask.fxgraph` | 3 |
| `fade_tex.fxgraph` | 3 |
| `full_platform_reveal.fxgraph` | 3 |
| `HDR.fxgraph` | 2 |
| `GlowAlpha.fxgraph` | 2 |
| `robe_fade.fxgraph` | 2 |
| `ForceSubtractive.fxgraph` | 2 |
| `Alpha_switch.fxgraph` | 2 |
| `Sphere_Mask2.fxgraph` | 2 |
| `RGBMult_Emissive_HDR_PreLight.fxgraph` | 2 |
| `HeightFade_byTime_TexInt.fxgraph` | 2 |
| `brain_corrupted.fxgraph` | 2 |
| `HueShift_Master.fxgraph` | 1 |
| `MuddlePos_Tex.fxgraph` | 1 |
| `AO_Glow.fxgraph` | 1 |
| `revive_maven.fxgraph` | 1 |

The growth graphs (`u_mask_alpha`, `uvgrow`, `planetransitionbyalpha`, `cosmic_fade`, `cosmic_morph`) control how the cosmic surfaces fade and grow — these are what make the arena dissolve into the void when the fight starts.

### 5.4 Notable effects, described

Each line is built only from the extracted files (timings are the `.ao` event times).

| Effect | What it looks like |
|---|---|
| **Phase shield** (`brain/beam_shield/BrainBeamShield.ao` + `brain/beam_down_phase/rig.ao`) | A cyan additive energy shield around the brain. `start` opens it: ground ring at 0.00 s, a sphere emit at 0.83 s, end-line at 2.26 s; `loop` then holds three emitters (`grad`, `idle_grd`, `circle`) on the `light`/`ptEmit`/`circle` bone groups. Sounds `BrainShieldStart`, `BrainShield.loop`. |
| **Beam down / ion cannon** (`brain/center_explosion/arena_explosion.ao`) | A beam slams down from above: `beam_down.pet` at 0.00 s, shock at 0.17 s, then nothing for ~3.8 s, then a burst cluster at 3.96–4.48 s (point, cylinder and circle emitters) — i.e. a **4-second channel then explosion**. Sound `WideExpBoom`. |
| **Arena-wide explosion** (`brain/arena_wide_explosion/wideexplosion.ao`) | Ground + midline build-up at 0.00 s, a `ping` at 3.97 s, then boom at 4.00–4.03 s across ground and midline. A 4-second wind-up covering the whole arena. |
| **Epic projectile** (`brain/on_act/epic_proj_01/ao/rig.ao`) | Orb charge + ground wake + circle at 0.22 s, then `dir_shoot` at 0.90 s: a ~0.7 s charge before it fires. Sound `EpicProjectileOnAct`. Played by `Melee` and `SpellProjectileCold` of the brain. |
| **Rotating brain-ball beams** (`rotating_fbb/orb_beams.ao`) | Two crossing beam strips (`loop_start_end` + `loop_end_start`) that loop continuously, with `Beam.loop` — the sweeping beams of the rotating orb ring. |
| **Void-sand projectile** (`brain/decelerating_projectile/rig.ao`) | Charge-up (`chargeup`), a ground slash under the projectile (`proj_ground`), and an impact transition with a ping at 0.62 s. Sounds `DecelProjStart`, `VoidZoneProj.loop`, `VoidZoneEnd`. This is the `MavenBrainVoidsandDaemon` actor's rig. |
| **Volatile orbit projectile** (`brain/projectiles/sml_projectile.ao`) | Small volatile orbs: `idle`, `projectile`, `spellcast`, `impact`, `death`, plus **enraged** variants (`enraged_idle`, `enraged_spellcast`). Sounds `Proj2.loop`, `Proj2Charge`, `Proj2Enraged.loop`. This is the `TheCollectorBrainOrbitDaemon` actor — its `.act` uses `stance2` for the enraged set. |
| **Buff orbs** (`buffs/buffing_orbs/buff_orbs.ao`) | The four elemental orbs the map Maven casts: a full animation set `idle`/`emerge`/`flinch`/`move`/`spellcast_01`/`explode`/`death`, with `buff_orb_*` particles and a `DamageBeam` sound on cast. This is the `TheCollectorMapOrb` actor's rig. |
| **Stasis pod** (`stasis_pod/stasis_pod.ao`) | `idle_stasis` by default, with a `fadeout` animation that fires the standard event `podFadeOut` (the pod dissolves rather than playing a particle burst). |
| **Memory-game teleport** (`memory_game/teleport/`) | `tele_out.epk` / `tele_in.epk` packs with `tele_burst1`, `tele_in_boom`, `tele_out_boom` particles and a `heightfade_bytime_texint.fxgraph` fade — the boss dissolves upward and reappears. |
| **Fight start** (`start_fight_01/rig.ao`, `idle_relaxed_01/`) | The emerge rig plus `fx_attachment.epk` and `start_fight.epk`, added by `Emerge`/`ChangeToStance1` in `TheCollectorBase.ot`. |

## 6. Evidence

| Claim | Level | Source |
|---|---|---|
| All clip names and animation names | read-in-build | the seven `.act` files |
| `extends` chains, states, actor hooks | read-in-build | the 26 `.ot` files |
| emitter shapes, blends, colours, lifetimes | read-in-build | the 231 `.pet` files |
| animation timing and which particle spawns | read-in-build | the 84 `.ao` JSON `animations` blocks |
| shader/glow behaviour | read-in-build | the 56 `.mat` files |
| which game mechanic a clip belongs to | **inferred** | clip name + state machine reading |

Extracted file inventory (404 files) is in `data/animations.json` → `extracted_files`.

