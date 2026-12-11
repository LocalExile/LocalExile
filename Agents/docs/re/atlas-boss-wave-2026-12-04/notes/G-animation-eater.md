# G — Animation tables and VFX assets of The Eater of Worlds

Boss: **The Eater of Worlds** (灭界者) — internal `Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss`
(`BaseMonsterType` row 9590, `Name` = "The Eater of Worlds", `MonsterTypes.Id` = `AtlasInvadersConsumeBoss`).

Companion data file: [`data/eater-animations.json`](../data/eater-animations.json) (425 KB, machine-readable).
Sibling docs already in this wave: [`F-skills-eater.md`](F-skills-eater.md), [`F-wiki-eater.md`](F-wiki-eater.md),
[`data/eater-skills.json`](../data/eater-skills.json) — this note cross-checks its `GrantedEffects.Id` / `ActionType.Id`
values against the animation files instead of re-deriving them.

Extraction root: `F:/LocalExile-RE-Database/Tools/re/out/eater_ggpk/` (254 files).
Extractor: `scripts/re/ggdump -- Client <out> <paths>`; `.act/.ao/.ot/.epk/.pet` are UTF-16LE.

**Evidence grading used throughout**

- `read-in-build` — the string/timing is transcribed from an extracted file, or a field value from
  `eater-skills.json` (which is itself derived from the client tables). No interpretation added.
- `inferred` — a link I reasoned to (skill → `.act` entry → clip, or colour from a material name). Always says why.
- Nothing here is a guessed clip name. Where a name is unknown or an alias is unresolved it is said so explicitly.

---

## 1. Path families and counts

| Listing | Count | Notes |
|---|---|---|
| `^metadata/monsters/atlascinvaders/consume` | **0** | that spelling does not exist; the token is `atlasinvaders` |
| `^metadata/monsters/atlasinvaders/` | **160** | real count for the whole Atlas-invader monster tree |
| `^metadata/monsters/atlasinvaders/consumemonsters/` | **56** | the Eater's monster dir (all extracted) |
| `^metadata/monsters/blackstar` | **0** | no monster dir by that name (`theblackstar`/`blackstar` exist only under `metadata/effects/...`) |
| `^metadata/effects/spells/monsters_effects/` | **36 754** | entire monster-effects tree |
| … filtered `consume\|eater\|tangle\|tentacle\|blackstar\|disintegrate\|stalker` | **714** | |
| … filtered including `doom` | **898** | |

The Eater's **effects live under `metadata/effects/spells/monsters_effects/atlasofworldsbosses/`**, in three folders:

| Folder | Total | `.epk` | `.pet` | `.ao` | `.trl` | role (read-in-build) |
|---|---|---|---|---|---|---|
| `thetangle/` | 152 | 6 | 81 | 40 | 8 | the boss body, beams, tentacle slams, donut telegraph, arena |
| `tangled_minions/` | 42 | 3 | 15 | 15 | 3 | the Eater's fodder (jellyfish / minions) |
| `touching_tentacle_orb/` | 25 | 4 | 12 | 7 | 1 | the **stalker orb** (`EASConsumeBossSummonStalkerOrbs`) |

That `thetangle` = the Eater is confirmed by asset paths inside the boss's own `.ot` (every `AddEffectPack` /
`PlayEffect` in `ConsumeBoss.ot` points under `AtlasofWorldsBosses/TheTangle/...`) — read-in-build.

> **Cross-boss reuse (read-in-build):** `ConsumeBoss.ot` plays the death effect
> `AtlasofWorldsBosses/CleansingFire/epk/boss_death.epk` on both `on_event_adddeathepk` and `on_spawned_dead`.
> `CleansingFire` is the *Searing Exarch* effects folder — the Eater's death burst is borrowed from the other
> Atlas invader boss, not authored under `TheTangle`.

---

## 2. `ConsumeBoss.act` — the master skill → animation map

`metadata/monsters/atlasinvaders/consumemonsters/consumeboss.act`, 2 422 bytes. Verbatim structure:

```
animated_object "Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss.ao"
{
	Idle = "idle_01";
	Run = "run_01";
	TakeHit = "flinch_01";
	Death = "death_01" effect ".../TheTangle/ao/on_act_death.ao" "animate";
	Melee = "attack_01";
		then "attack_02";
	SpellAreaOfEffect = "epic_slam_01";
	SpellAreaOfEffectLightning = "beam_01" effect ".../TheTangle/ao/on_act_beam_blast.ao" "animate";
	SpellAreaOfEffectCold = "beam_uber_01" effect ".../TheTangle/ao/on_act_beam_blast.ao" "animate";
	DodgeForward = "dash_01";
	DodgeBack = "dash_slam_01";
	GroundSlam = "slam_01";
	ChangeToStance3 = "pizza_spin_start_01" effect ".../TheTangle/ao/on_act_pizza_start.ao" "animate";

	stance stance2
	{
		Idle = "entrance_idle_01";
		ChangeToStance1 = "entrance_01";
	}

	stance stance3
	{
		Idle = "pizza_spin_loop_01";
		ChangeToStance1 = "pizza_spin_end_01";
		SpellBuff = "pizza_spin_stunned_end_01";
	}
}
movement_speed 600
action_set monster
```

**Animation table (read-in-build)**

| scope | action | clip sequence | inline effect |
|---|---|---|---|
| root | `Idle` | `idle_01` | — |
| root | `Run` | `run_01` | — |
| root | `TakeHit` | `flinch_01` | — |
| root | `Death` | `death_01` | `TheTangle/ao/on_act_death.ao` `"animate"` |
| root | `Melee` | `attack_01` → `attack_02` | — |
| root | `SpellAreaOfEffect` | `epic_slam_01` | — |
| root | `SpellAreaOfEffectLightning` | `beam_01` | `TheTangle/ao/on_act_beam_blast.ao` `"animate"` |
| root | `SpellAreaOfEffectCold` | `beam_uber_01` | `TheTangle/ao/on_act_beam_blast.ao` `"animate"` |
| root | `DodgeForward` | `dash_01` | — |
| root | `DodgeBack` | `dash_slam_01` | — |
| root | `GroundSlam` | `slam_01` | — |
| root | `ChangeToStance3` | `pizza_spin_start_01` | `TheTangle/ao/on_act_pizza_start.ao` `"animate"` |
| stance2 | `Idle` | `entrance_idle_01` | — |
| stance2 | `ChangeToStance1` | `entrance_01` | — |
| stance3 | `Idle` | `pizza_spin_loop_01` | — |
| stance3 | `ChangeToStance1` | `pizza_spin_end_01` | — |
| stance3 | `SpellBuff` | `pizza_spin_stunned_end_01` | — |

`movement_speed 600`, `action_set monster`.

Three stances, and the transition graph is explicit only in one direction: root exposes `ChangeToStance3` (→
**stance3**), and stance3 exposes `ChangeToStance1` (→ back to root). The root block has **no** `ChangeToStance1`.

**stance2 is the intro/emerge stance.** It is not entered by an animation: the monster is *placed* in it at spawn —
read-in-build, `eater-skills.json` lists the `ConsumeBoss` variant #0 with `"Stance": "stance2"`. Leaving it means
playing `entrance_01`, whose last event (`OpenScreams`/`OpenVocal`/`OpenAir`/`Tentacles` at 2.508 s) is the reveal,
after which the boss is in stance1/root and can reach stance3.

**Two clips named by the `.act` carry no per-animation entries in the `.ao`** (read-in-build, absence checked):
`entrance_idle_01` and `pizza_spin_stunned_end_01`. `pizza_spin_loop_01` has **SoundEvents only**. Treat all three as
plain loops/one-shots with no particle/sound bindings rather than "missing data".

---

## 3. `ConsumeBoss.ao` — what each clip actually does

`metadata/monsters/atlasinvaders/consumemonsters/consumeboss.ao`, 73 562 bytes.
`extends "Metadata/Parent"`, controller model `Art/Models/MONSTERS/TangledBoss/rig.amd`.

```
AnimationController
{
	metadata = "Art/Models/MONSTERS/TangledBoss/rig.amd"
	view_of = "beam_01"
		view_name = "beam_uber_01"
		view_exclude_event = "StandardEvent"
```

So **`beam_uber_01` is a *view* (compact variant) of `beam_01`** with `StandardEvent`s excluded by default —
read-in-build. `Metadata/Parent.ao` is an empty abstract stub (`BaseAnimationEvents`, `AnimationController`,
`AttachedAnimatedObject`, `Hull`, plus client-side `ClientAnimationController`, `AnimatedRender`, `SkinMesh`,
`SoundEvents`, `BoneGroups`, `ParticleEffects`, `TrailsEffects`, `VolumetricEffects`, `Lights`, `EffectPack`) —
it contributes no clips, which is why the whole clip set is visible in this one file.

The `.ao` carries **four** sections. `t` is seconds from clip start; `t_end` is the *last event's* time, **not** the
clip length (the clip length lives in the `.amd`, which is not in the GGPK as text).

### 3.1 `AnimationController` — named contact markers (read-in-build)

| clip | t_end | events (t → name) |
|---|---|---|
| `beam_01` | 1.838 | 0.002 `start_face` (data `"165 0"`) · 1.638 `end_face` · 1.838 `contact` (position `-1.138, -156.270, -283.238`) |
| `dash_01` | 1.150 | 0.267 `leave_ground` · 1.150 `hit_ground` |
| `dash_slam_01` | 2.979 | 0.267 `leave_ground` · 1.200 `hit_ground` · 1.370 `shield` · 2.979 `slam` · 2.979 `end_shield` |
| `death_01` | 4.391 | 0.267 `adddeathepk` · 4.382 `adddeathgrd` · 4.391 `hidebubble` |
| `epic_slam_01` | 2.296 | 2.296 `contact` · 2.296 `tentacle` |
| `pizza_spin_end_01` | 1.287 | 1.287 `wave` |
| `pizza_spin_start_01` | 2.570 | 1.074 `teleport_out` · 1.085 `teleport` · 1.099 `teleport_in` · 1.988 `pizza_slice` · 2.570 `spawn_orb` |
| `slam_01` | 2.972 | 1.533 `shield` · 2.972 `contact` · 2.972 `end_shield` |
| `beam_uber_01` | 2.178 | 0.002 `start_face` · 1.859 `contact` · 1.991 `end_face` · 1.997 `contact` · 2.178 `contact` |

The `pizza_spin_start_01` marker set is the cleanest read on the ultimate's shape: **teleport out at 1.074 s, land at
1.085 s, teleport in at 1.099 s, the "pizza slice" fires at 1.988 s, the beam orb spawns at 2.570 s.** All three
teleports happen inside 25 ms, so the boss blinks rather than walks.

### 3.2 `ParticleEffects` — the visible VFX per clip (read-in-build)

| clip | t | `.pet` | bone |
|---|---|---|---|
| `attack_01` | 0.621 | `melee_01.pet` | `grp_melee_01` |
| `attack_02` | 0.664 | `melee_02.pet` | `grp_melee_01` |
| `dash_01` | 0.682 | `dash_lightning.pet` | `grp_dash_mid` |
| `dash_slam_01` | 1.370 | `on_act_orb_dash.pet` | `grp_orb` |
| `death_01` | 0.347 | `death_on_act.pet` ×2 | `grp_body_line` |
| `entrance_01` | 0.134 | `emerge_lightning.pet` | `grp_hip` |
| `epic_slam_01` | 0.721 | `on_act_orb_epic.pet` ×2 | `grp_R_Weapon`, `grp_L_Weapon` |
| `epic_slam_01` | 2.515 | `on_act_beam.pet` ×2 | `grp_L_Weapon`, `grp_R_Weapon` |
| `pizza_spin_start_01` | 0.350 | `on_act_orb_pizza.pet` ×2 | `grp_R_Weapon`, `grp_L_Weapon` |
| `pizza_spin_end_01` | 0.085 | `on_act_orb_pizza_end.pet` ×2 | `grp_R_Weapon`, `grp_L_Weapon` |
| `slam_01` | 0.111 / 0.118 | `on_act_orb.pet` ×2 | `grp_L_Weapon`, `grp_R_Weapon` |
| `slam_01` | 1.533 | `on_act_orb_flash.pet` | `grp_orb` |

Note `epic_slam_01` emits **twice**: the weapon orbs at 0.721 s (the swing) and `on_act_beam` at **2.515 s**, which
is where the "tentacles erupt from the ground" part of the slam reads.

### 3.3 `TrailsEffects` (read-in-build)

| clip | t | `.trl` | bones |
|---|---|---|---|
| `dash_01` | 0.562 | `dash_trail.trl` | `grp_R_wingspan`, `grp_L_Wingspan` |
| `dash_slam_01` | 0.341 | `dash_trail.trl` | same |
| `death_01` | 0.029 | `on_act_trail_01.trl` | `grp_L_Weapon`, `grp_R_Weapon` |
| `entrance_01` | 0.023–0.026 | `red_trail.trl` ×3 (`grp_wing_01..03`) + `wings.trl` ×2 (`grp_L_Wings`, `grp_R_Wings`) | — |
| `epic_slam_01` | 3.452 / 3.462 | `on_act_trail.trl` ×2 | weapons |
| `slam_01` | 0.106 | `on_act_trail.trl` ×2 | weapons |

`entrance_01` is the only clip that lights up the **wings** (5 trails) — that is the emerge pose.

### 3.4 `SoundEvents` (read-in-build, event names only)

| clip | t_end | sound events |
|---|---|---|
| `attack_01` / `attack_02` | 0.569 / 0.735 | `VO_Attack`, `Attack`, `WetMovementSmall` |
| `beam_01` | 0.198 | `Tentacles`, `BeamLayer` |
| `dash_01` | 0.579 | `DashAir`, `Tentacles` ×2 |
| `dash_slam_01` | 1.324 | `DashAir`, `Tentacles`, `Slam_Charge_Stereo`, `SmallDash`, `Slam_Start` |
| `death_01` | 4.176 | `Death`, `DeathImpact` |
| `entrance_01` | 2.508 | `OpenScreams`, `OpenVocal`, `OpenAir`, `Tentacles` ×2 |
| `epic_slam_01` | 3.474 | `WetMovementSmall`, `EpicSlamCast`, `EpicSlamCastThunder`, `Attack` |
| `flinch_01` | 0.000 | `WetMovementSmall`, `VO_Flinch`, `Tentacles` |
| `idle_01` | 2.087 | `FlyLoopIdle`, `IdleTentacles`, `VO_Breathe`, `VO_IdleGrowl` |
| `pizza_spin_loop_01` | 0.000 | `IdleTentacles` |
| `pizza_spin_start_01` | 2.574 | `MegaBeamCharge`, `WetMovementSmall` ×5, `MegaBeamCast` |
| `run_01` | 0.902 | `FlyLoop`, `RunTentacles`, `VO_IdleChase` |
| `slam_01` | 1.533 | `Slam_Charge_Stereo`, `Tentacles`, `Slam_Hands` ×2, `Slam_Start` |

The boss **flies**: `idle_01` plays `FlyLoopIdle` and `run_01` plays `FlyLoop` (read-in-build).

---

## 4. The other monsters' `.act` tables

### 4.1 `ConsumeBossTentacle.act` — the big ground tentacle (read-in-build)

`animated_object "…/ConsumeBossTentacle.ao"`, `movement_speed 0`, `action_set monster`.

| action | clip(s) |
|---|---|
| `Idle` | `idle_underground_01` |
| `Run` | `@Idle` (alias) |
| `Emerge` | `@Idle` |
| `TakeHit` | `@Idle` |
| `Death` | `@Idle` |
| `Melee` | `attack_01` |
| `OffMelee` | `attack_02` |
| `HeavyStrike` | `epic_slam_01` |

The tentacle **cannot be hurt or killed by animation**: every non-attack action is an alias of the underground idle.
`ConsumeBossTentacle.ot` adds `DiesAfterTime { time_until_death = 10.0f }` and `Stats { base_deal_no_damage = 1 }`
(read-in-build) — it is a *prop with a lifetime*, not a monster.

`ConsumeBossTentacle.ao` (model `Art/Models/MONSTERS/GiantTentacle/Animations/TangledBoss/rig.amd`):

| clip | t_end | markers | particles | trails |
|---|---|---|---|---|
| `attack_01` | 1.233 | 0.681 `contact`, 1.233 `hole_despawn` | `tentacle_slam_shock.pet`, `tentacle_slam_box.pet` ×2, `line_slam_01.pet` ×2 | — |
| `attack_02` | 0.779 | `contact`, `hole_despawn` | same set | — |
| `epic_slam_01` | 5.603 | `emerge`, `contact`, `retract`, `submerged` | — | 1 trail @3.319 |

**Hitbox (read-in-build, from the `Melee` block's `melee_data`):** `epic_slam_01` = `shape "Rectangle"`,
**width 138.0, length 427.746**, active between key_frame `t=0.4699` (amount 0.0) and `t=0.4809` (amount 1.0) —
a single ~11 ms sweep along the telegraphed line. Socket bones it comes from: `aux_slam_01..05` and `aux_box_01`
on `root_jntBnd`.

### 4.2 `ConsumeBossStalkerOrb.act` — the stalker orb (read-in-build)

```
animated_object "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/TheTangle/ao/chasing_orb.ao"
{
	Idle = "idle";
	Run = "@Idle";
	Emerge = "start";
	Death = "end";
}
movement_speed 200
action_set monster
```

The stalker orb has **no art of its own**: its `.act` points straight at the boss's `chasing_orb.ao`. Its `.ot`
(`ConsumeBossStalkerOrb.ot`) `extends "Metadata/Monsters/Daemon/AbstractDaemon"`, `basic_action = "Emerge"` +
`"MoveForced"`, `Pathfinding { immobile = false }`, `Positioned { blocking = false; collision_hull_type = "projectile";
locked_orientation = true }`, and a **commented-out** `DiesAfterTime { time_until_death = 60.0f }` — so the 60 s life
is disabled in this build (read-in-build; the block is `/* … */`).

### 4.3 Fodder

| `.act` | model | clips (read-in-build) |
|---|---|---|
| `ConsumeFodder1.act` | `TangledMinion/rig.amd` | `Idle idle_01`, `Run run_01`, `Emerge emerge_01`, `TakeHit flinch_01`, `Death death_01`, `Melee attack_01`, `SpellAreaOfEffectLightning lightning_screech_01`, `DodgeLeft dash_left_01`, `DodgeRight dash_right_01` (all `TakeHit*`/`Death*` are `@` aliases) |
| `ConsumeFodder2.act` | `TangledJellyFish/rig.amd` | `Idle idle_01`, `Run "run_01:weight=70, run_02:weight=30"` + `then` the same pair, `Emerge emerge_01`, `TakeHit flinch_bwd_01`, `Death death_01`, `Melee attack_01 → attack_02`, `SpellProjectileLightning`/`SpellAreaOfEffect lightning_arc_01`; **stance2** = flying: `Idle flying_idle_01`, `Run flying_run_01`, `Emerge flying_emerge_01` + `effect_detached …/Tangled_Minions/ao/small_jelly_emerge.ao` |
| `ConsumeFodder3.act` | `HalfSkeleton/rig.amd` | `Idle idle`, `Run run`, `TakeHit flinch`, `Death "death,death1,death2,death3"`, `Melee attack1 → attack2` |
| `ConsumeFodder4.act` | — | `Idle idle`, `Run run`, `TakeHit flinch`, `Death "death,death1,death2,death3,death4"`, `Melee attack`, `Snipe spellcast_projectile` |
| `ConsumePhantasm.act` | `TentacleOrb/rig.amd` | `Idle idle_01`, `Death death_01`, everything else aliases `@Death` |
| `ConsumePhantasmDaemon.act` | **`Touching_Tentacle_Orb/sml_portal.ao`** | `Idle idle`, `Emerge emerge`, `Death vanish`, rest alias `@Death` |

`ConsumeFodder2`'s `Run` uses **weighted random clip selection** (`weight=70` / `weight=30`) then repeats the same
pair on the `then` line — the only weighted entry in this family.

---

## 5. Which animation does skill *X* play

Source of the skill names/action types: [`data/eater-skills.json`](../data/eater-skills.json) (32 granted effects on
`ConsumeBoss`). Column "action type" is that file's `ActionType.Id` (read-in-build). Column "grade" grades **the link
from the skill to the `.act` entry**, not the existence of the clip.

The `.act` lookup keys are action names, so an `ActionType.Id` that is *literally present* in the `.act` is a
mechanical match; anything else is a reasoned link.

| `GrantedEffects.Id` | active skill | action type | `.act` entry | clip(s) | grade |
|---|---|---|---|---|---|
| `MeleeAtAnimationSpeedUnique` | `melee` | `Melee` | `ConsumeBoss.Melee` | `attack_01` → `attack_02` | read-in-build (name match) |
| `ConsumeBossTentacleSlap1` | `melee` | `Melee` | `ConsumeBossTentacle.Melee` | `attack_01` | read-in-build (name match) |
| `ConsumeBossTentacleSlap2` | `melee` | `Melee` | `ConsumeBossTentacle.Melee` | `attack_01` | read-in-build (name match) — 2nd variant of same entry |
| `GSConsumeBossDisintegrateBeam` | `geometry_spell` | `GeometrySpell` | `SpellAreaOfEffectLightning` | `beam_01` + `on_act_beam_blast.ao` | inferred — only lightning-labelled beam entry; `.ot` state `beam` attaches `mega_beam_orb.ao` as `death_beam` |
| `GSConsumeBossDisintegrateBeamTriggered` | `geometry_spell` | `GeometrySpell` | `SpellAreaOfEffectLightning` | `beam_01` | inferred — same family, triggered variant |
| `EASConsumeBossUberBeam` | `empty_action_spell` | `EmptyActionSpell` | `SpellAreaOfEffectCold` | `beam_uber_01` | inferred — "Uber" ↔ the `_uber_` view clip; the only Cold-labelled beam entry |
| `ConsumeBossDoomLaser` | `single_ground_laser` | `SingleGroundLaser` | (no `.act` key) — driven by the `beam` state | `beam_01`/`beam_uber_01` + attached `mega_beam_orb.ao` | inferred — `.ot` has `EndGroundLaser`/`end_ground_laser` and attaches `death_beam`; no laser-named clip exists |
| `GTConsumeBossTentacleDonut` | `geometry_trigger` | `GeometryTrigger` | `ChangeToStance3` → **stance3** `Idle` → `ChangeToStance1` | `pizza_spin_start_01` → `pizza_spin_loop_01` → `pizza_spin_end_01` | inferred — "donut" = annulus = the `pizza_*` clip family; `pizza_cone.ao`/`pizza_wave.ao` are the ring telegraph + wave |
| `GTConsumeBossTentacleDonutUber` | `geometry_trigger` | `GeometryTrigger` | same as above | same | inferred |
| `GSTangleUltimateNuke` | `geometry_spell` | `GeometrySpell` | `ChangeToStance3` | `pizza_spin_start_01` (+ `on_act_pizza_start.ao`) | inferred — `.ot` `Actor { on_start_ChangeToStance3 = QueueTextAudio( ConsumeBossUltimateRandom …) }` marks `ChangeToStance3` as *the ultimate*, and it is the only stance entry the root `.act` exposes |
| `GSConsumeBossSlam` | `geometry_spell` | `GeometrySpell` | `SpellAreaOfEffect` **or** `GroundSlam` | `epic_slam_01` **or** `slam_01` | **unresolved** — see note below |
| `GSConsumeBossDashSlam` | `geometry_spell` | `GeometrySpell` | `SpellAreaOfEffect` / `GroundSlam` / `DodgeBack` | `epic_slam_01` / `slam_01` / `dash_slam_01` | **unresolved** |
| `DTTConsumeBossDash` | `dash_to_target` | `DashToTarget` | `DodgeForward` | `dash_01` | inferred — the only forward dash clip; no `DashToTarget` key exists |
| `DTTConsumeBossDashSlam` | `dash_to_target` | `DashToTarget` | `DodgeBack` | `dash_slam_01` | inferred — `dash_slam_01` is the one clip that chains `shield`→`slam`→`end_shield` |
| `GAConsumeBossTentacleSlam` | `geometry_attack` | `GeometryAttack` | spawned `ConsumeBossTentacleObject` | `epic_slam_01` | inferred-strong — `.ot` `Positioned { on_initial_position_set = { PlayAnimation( epic_slam_01 ); } }`, `scale = 225` |
| `GAConsumeBossTentacleSlamEmerge` | `geometry_attack` | `GeometryAttack` | `ConsumeBossTentacle.HeavyStrike` | `epic_slam_01` | inferred |
| `GAConsumeBossTentacleSlamRetract` | `geometry_attack` | `GeometryAttack` | `ConsumeBossTentacle` `on_end_epic_slam_01` handler | `epic_slam_01` → `submerge` on `my_hole` | read-in-build for the handler; inferred for the skill link |
| `GAConsumeBossTentacleSlamSmall` | `geometry_attack` | `GeometryAttack` | `ConsumeBossTentacleObject`, `scale` variant | `epic_slam_01` | inferred |
| `GTConsumeBossTentaclePattern1` … `Pattern5`, `PatternUber` | `geometry_trigger` | `GeometryTrigger` | spawned tentacle objects in a pattern | `epic_slam_01` each | inferred — spawns `ConsumeBossTentacleObject`, which forces `epic_slam_01` |
| `GTConsumeBossTentacleRuckusUber` | `geometry_trigger` | `GeometryTrigger` | tentacle objects | `epic_slam_01` | inferred |
| `EASConsumeBossOmegaTentacles` | `empty_action_spell` | `EmptyActionSpell` | tentacle objects | `epic_slam_01` | inferred |
| `EASConsumeBossOmegaTentacleSlam` | `empty_action_spell` | `EmptyActionSpell` | tentacle objects | `epic_slam_01` | inferred |
| `EASConsumeBossSummonStalkerOrbs` | `empty_action_spell` | `EmptyActionSpell` | spawns `ConsumeBossStalkerOrb` | `chasing_orb.ao`: `start` → `idle` → `end` | read-in-build (the orb's `.act` names exactly those three) |
| `EASConsumeBossBonked` | `empty_action_spell` | `EmptyActionSpell` | — | `flinch_01` (`TakeHit`) | inferred |
| `SOConsumeBossBigTentacle`, `…2`, `…Uber` | `spawn_object` | `SpawnObject` | spawns `ConsumeBossTentacle` / `ConsumeBossTentacleAltar` | `idle_underground_01` → `attack_01` | inferred |
| `CGEConsumeBossOrbDrippings` | `monster_cast_ground_effect` | `CastGroundEffect` | `orb_grd_effect.ao` (`fadein`/`loop`) | — | inferred |
| `SSMAtlasInvadersConsumeBossTentacles`, `…MegaTentacles` | `summon_specific_monsters_on_target` | `SummonSpecificMonsters` | spawns monsters | — | n/a (no animation of its own) |
| `DoLiterallyNothing` | `do_nothing` | `DoNothing` | — | — | n/a |
| `KalguurAdmiral*` (5) | — | `GeometrySpell`/`SpawnObject`/`GeometryTrigger` | — | — | **not Eater skills** — they ride along on the same monster row; ignore |

> **Unresolved: `GSConsumeBossSlam` / `GSConsumeBossDashSlam`.** Both use `ActionType.Id = GeometrySpell`, which is
> **not** a key in `ConsumeBoss.act`. The candidates are `SpellAreaOfEffect` (`epic_slam_01`), `GroundSlam`
> (`slam_01`) and `DodgeBack` (`dash_slam_01`). The `.ao` distinguishes them clearly — `epic_slam_01` emits
> `on_act_beam` at 2.515 s and markers `contact`+`tentacle`; `slam_01` emits `on_act_orb`/`on_act_orb_flash` and
> `shield`→`contact`→`end_shield`; `dash_slam_01` adds `leave_ground`/`hit_ground` first. Settling this needs a
> live capture (see [`localexile-client-shots`]), not more static reading. Do **not** guess.

The generic-action-type problem is worth stating plainly: 30 of the 32 granted effects use one of
`GeometrySpell`, `GeometryTrigger`, `EmptyActionSpell`, `SpawnObject`, `GeometryAttack`, `CastGroundEffect`,
`SummonSpecificMonsters`, `DoNothing` — none of which appear in any `.act` here. Only `Melee` (3 skills) matches a
`.act` key verbatim. The client's action-name → `.act`-key resolution for the generic types is therefore **not**
determined by these files and must come from `ActionTypes`/animation-graph code, not from asset text.

---

## 6. `.ot` metadata — states, actors, client blocks (verbatim)

### 6.1 `ConsumeBoss.ot` (12 154 bytes)

```
version 3
extends "Metadata/Monsters/AtlasInvaders/AtlasInvaderBossBase"

Actor
{
	basic_action = "ChangeToStance1"
	basic_action = "ChangeToStance3"
}

Functions
{
	EndGroundLaser = { DispatchActionEvent( end_ground_laser ); }
}

StateMachine
{
	define_shared_state = "emerge; beam;"
}

client
{
	Animated
	{
		on_pizza_spin_end_01 = { QueueTextAudio( ConsumeBossGenericAttackRandom , '.../ConsumeBoss'); }
		on_event_teleport_out_for_pizza_spin_start_01 = { PlayEffect( '.../TheTangle/ao/teleport_out.ao' ); }
		on_event_teleport_in_for_pizza_spin_start_01  = { PlayEffect( '.../TheTangle/ao/teleport_in.ao' ); }
		on_event_adddeathepk = { AddEffectPack( '.../AtlasofWorldsBosses/CleansingFire/epk/boss_death.epk' ); }
		on_event_hidebubble = { DetachAllOfType( '.../attachments/ConsumeBossJellyHeld.ao' ); }
		on_end_pizza_spin_end_01         = { DetachAllOfType( '.../TheTangle/ao/mega_beam_orb.ao' ); }
		on_end_pizza_spin_stunned_end_01 = { DetachAllOfType( '.../TheTangle/ao/mega_beam_orb.ao' ); }
	}
	…
}
```

The `on_event_*_for_<clip>_01` handlers confirm the marker names in §3.1 are *wired*, not decorative: `teleport_out`
and `teleport_in` inside `pizza_spin_start_01` each spawn their `.ao`.

Client `StateMachine` (verbatim, shortened paths):

```
on_state_emerge_1 = { QueueTextAudio( ConsumeBossIntroRandom , '…/ConsumeBoss'); }

on_state_beam_1 =
{
	AddAttached( '…/TheTangle/ao/mega_beam_orb.ao', death_beam, 0.55 );
	PlayAnimationAttached( '…/TheTangle/ao/mega_beam_orb.ao', start );
}
create_state_beam_1 = { AddAttached( … death_beam, 0.55 ); PlayAnimationAttached( …, idle ); }
create_state_beam_2 = { AddAttached( … death_beam, 0.55 ); PlayAnimationAttached( …, idle ); }
on_state_beam_2 = { PlayAnimationAttached( '…/mega_beam_orb.ao', idle ); }
on_state_beam_3 = { PlayAnimationAttached( '…/mega_beam_orb.ao', end ); }
```

So the shared state machine is exactly **`emerge`** and **`beam`** (3 sub-steps), and the visible beam source is an
*attached* object named `death_beam` at **0.55 scale** playing `start` → `idle` → `end` from
`mega_beam_orb.ao`.

`Life` block (verbatim): `on_spawned_alive` adds `TheTangle/EPK/body_idle.epk`; `on_spawned_dead` adds
`CleansingFire/epk/boss_death.epk` and detaches `ConsumeBossJellyHeld.ao`; `on_death` removes `body_idle.epk` and
queues `ConsumeBossDefeatedRandom`.

`Actor` block: `on_start_ChangeToStance3 = { QueueTextAudio( ConsumeBossUltimateRandom …) }` and
`on_end_ChangeToStance1 = { DetachAllOfType( mega_beam_orb.ao ) }`.

`Functions`: `CreateLightOn`/`CreateLightOff` attach `boss_light.ao` on `aux_light_attach` and play
`light_idle_on` / `light_idle_off`; `TurnLightOn`/`TurnLightOff` play `light_on`/`light_off` then queue the idle
variant; `SetMegaBeamSoundParam = { SetGlobalAudioParam( MegaBeamSize, arg1 ); }`.

`Preload` (read-in-build) — the boss pre-warms these, i.e. they are all reachable in the fight:
`boss_light.ao`, `beam_hit.ao`, `maven_zap.ao`, `maven_boss_explode.ao`, `teleport_out.ao`, `teleport_in.ao`,
`death_grd.ao`, and `TheTangle/EPK/body_idle.epk`.

`GlobalAudioParamEvents { life_percent_param = "TangleLifePercentage"; life_percent_is_boolean = true }` — the audio
engine is driven by the boss's life percentage (read-in-build).

### 6.2 The chain

- `ConsumeBoss.ot` `extends "Metadata/Monsters/AtlasInvaders/AtlasInvaderBossBase"` →
  that file `abstract` `extends` `AtlasInvaderMonsterBase` **and** `Metadata/Monsters/BossLight` **and**
  `Metadata/Monsters/BossLifeBar`; adds `Life { corpse_usable = false }`,
  `Stats { set_additional_life_scaling_index = 8 }`.
- `AtlasInvaderMonsterBase.ot` `abstract` `extends "Metadata/Monsters/Monster"`; adds
  `BaseEvents { set_is_primordial_influenced = true }`, `StateMachine { define_shared_state = "visible;" }`,
  `Stats { map_related_item_drop_chance_+%_final_from_league = -70 }`.
- `ConsumeMonsterBase.ot` (fodder base) `abstract` `extends AtlasInvaderMonsterBase`, adds
  `BaseEvents { set_is_tangle_influenced = true }` and a client `StateMachine` with `visible_0` → `DisableRendering`
  / `visible_1` → `EnableRendering` + `PlayEffect( TheTangle/ao/spawn.ao )` + `AddEffectPack( TangleSpawnInEPK )`.
- `.ao` chain: `ConsumeBoss.ao` → `Metadata/Parent.ao` → `nothing`. `Metadata/Parent.ao` is the empty abstract stub,
  so no clip inheritance anywhere in this family.

### 6.3 `ConsumeBossTentacleObject.ot` (the spawned tentacle prop)

```
extends "nothing"
BaseEvents { server_only = true }
Animated
{
	animated_object = "…/ConsumeBossTentacle.ao"
	on_end_epic_slam_01 = { this.my_hole.PlayAnimation( submerge ); Delete(); }
}
Positioned
{
	scale = 225
	on_initial_position_set = { PlayAnimation( epic_slam_01 ); }
}
```

`scale = 225` against the tentacle rig. `this.my_hole` refers to the `tentacle_hole.ao` attached object — the
`.ot` preloads `TheTangle/ao/tentacle_hole.ao` and `TheTangle/ao/on_act_tentacleSlam.ao`.

Useful tiny `.ot`s: `ConsumeBossStalkerOrbSpawner.ot` and `ConsumeBossStalkerOrbTarget.ot` are both
`extends "nothing"` + `BaseEvents { server_only = true }` (pure markers, no art);
`attachments/TouchingOrb.ot` is `extends "nothing"` with nothing else.

---

## 7. VFX catalogue

All 195 effect files were extracted; `.epk` = bone→`.pet` binding list + render passes; `.pet` = emitters with a
`.mat` and parameters; `.ao` = animation/particle/trail/sound event table. `emit_colour` is **`1 1 1 1` (white) on
essentially every emitter**, so the visible colour comes from the `.mat`/texture, not from the emitter — worth knowing
before anyone tries to recolor a skill by editing emitter colour.

### 7.1 `thetangle/ao/` — 40 effect `.ao`

| File | Animation names (read-in-build) | What it is |
|---|---|---|
| `mega_beam_orb.ao` | `end`, `idle`, `start` | the orb the boss holds during the beam; attached by the `beam` state as `death_beam` at 0.55 scale; `on_end_start = { PlayAnimation( idle ); }` |
| `beam_blast.ao` | `animate` | face beam blast (`…/Tangled/MBs/lance_beam/face_beam.amd`) |
| `beam_hit.ao` | `animate` | beam impact (`maven_orb_impact/beam_hit.amd`) |
| `beam_hit_aoe.ao` | `animate` | impact + **ScreenShake** (`fusion_beam_hit/beam_pulse.amd`) |
| `focus_beam.ao` | `end`, `loop`, `start` | channelled beam (`channel_beam/rig.amd`) |
| `focus_beam_aoe.ao` | `idle`, `start` | beam ground AoE (`channel_beam_AoE/rig.amd`) |
| `focus_beam_pulse.ao` | `animate` | beam pulse (`channel_beam_pulse/pulse.amd`) |
| `fusion_charge_beam.ao` | `animate` | charge-up beam (`channel_beam_charge/charge_beam.amd`) |
| `fusion_beam_explode.ao` | `animate` | beam explode + ScreenShake (`channel_beam_explode/explode.amd`) |
| `on_act_beam_blast.ao` | `animate` | **the `.act`-triggered beam burst** (used by `SpellAreaOfEffectLightning`/`Cold`) |
| `on_act_death.ao` | `animate` | **the `.act`-triggered death burst** |
| `on_act_pizza_start.ao` | `animate` | **the `.act`-triggered donut start** |
| `on_act_tentacleslam.ao` | `animate` + ScreenShake | **the `.act`-triggered tentacle slam** (preloaded by the tentacle object) |
| `pizza_cone.ao` | `cone_fill`, `cone_filled` | the **donut sector telegraph** — fills, then holds filled |
| `pizza_wave.ao` | `animate` + ScreenShake | the donut's expanding wave (`pizza_thing_explode/wave.amd`) |
| `slam.ao` | `animate` + ScreenShake | ground slam |
| `slam_aoe_indicator.ao` | `animate` | slam ground indicator (`OnActs/slam.amd`) |
| `dash_slam_aoe_indicator.ao` | `animate` | dash-slam indicator (same `.amd` as the slam indicator) |
| `tentacle_hole.ao` | `emerge` (`on_emerge = QueueAnimation( idle )`, `on_end_submerge = game_object.Delete()`) | the hole in the ground a tentacle comes out of |
| `teleport_in.ao` / `teleport_out.ao` | `animate` each | the blink, played on the `teleport_in`/`teleport_out` markers of `pizza_spin_start_01` |
| `spawn.ao` | `animate` | fodder/minion spawn-in |
| `death_grd.ao` | — (`extends "Metadata/FmtParent"`, `FixedMesh … death_decal/grd.fmt`) | **ground decal** left by death, not a particle |
| `drown.ao` | — (`extends "Metadata/FmtParent"`, `AnimatedRender`/`RenderPasses`) | the drown/ink overlay used by the stalker orb |
| `drowning_audio.ao` | `animate` (sound only, `Art/Models/Misc/soundloop.amd`) | looping drown audio |
| `maven_idle.ao` | `idle` (+ 1 trail) | Maven-orb idle glow |
| `maven_zap.ao` | `animate` | zap (`CleansingFire/MBs/maven_zap/maven_zap.amd` — borrowed from the Exarch folder) |
| `maven_boss_explode.ao` | `animate` | orb explode on the boss (same `.amd` as `beam_hit`) |
| `maven_orb_impact.ao` | `end`, `idle`, `impact` | orb impact (`CleansingFire/MBs/orb_projectile/rig.amd`) |
| `maven_orb_radius.ao` | — (no animation blocks) | orb radius ring |
| `mavenchargeorbtemp.ao` | `storm_charged`, `storm_end`, `storm_endcharged`, `storm_idle`, `storm_start`; `view_of "storm_start"` / `view_name "storm_off"` | **MTX orbs** (`Art/Microtransactions/spell/orb_celestial/stormcloud/rig.amd`) re-used as a charge orb |
| `chasing_orb.ao` | `idle`, `start` | **the stalker orb's own art** (`ConsumeBossStalkerOrb.act` points here) |
| `boss_light.ao` | — (lights only; `light_on`/`light_off`/`light_idle_on`/`light_idle_off` are the names the `.ot` plays) | attached light on `aux_light_attach` |
| `hand_light.ao` | — (lights only, `light_idle_on` default) | hand light |
| `env_wisps_01.ao` / `env_wisps_02.ao` | `animate` | arena wisp clusters (`wisp_cluster_01.amd` / `wisp_single_01.amd`) |
| `environment_wisps.ao` | `animate` | arena wisp box (`env/envbox.amd`) |
| `tangle_wave.ao` | `animate` | influence wave (`CleansingFire/MBs/influence_wave/` — borrowed) |
| `orb_grd_effect.ao` | `fadein`, `loop` | the orb-drippings ground effect (`CGEConsumeBossOrbDrippings`) |
| `on_hit.ao` | `animate` | generic hit spark (`League_Hellscape/mob_corpus_mindflayer/MBs/zap/zap.amd`) |

### 7.2 `thetangle/epk/` — 6

| `.epk` | Contents (read-in-build) |
|---|---|
| `body_idle.epk` | render pass `body_idle_epk_pass0.mat`; binds `body_lightning.pet` to `grp_tentacle_01` **and** `grp_tentacle_02` — the standing lightning on the two big tentacles; added on `on_spawned_alive`, removed on `on_death` |
| `orb_consume_fadein.epk` | pass `orb_consume_fadein_epk_pass1.mat`; `AttachedObject "<root>" drowning_audio.ao`, `AttachedObject "root" drown.ao` — the "being consumed" look |
| `spawn_in.epk` | pass `spawn_in_epk_pass0.mat` |
| `fodder2_spawn_in.epk` | pass `fodder2_spawn_in_epk_pass0.mat` |
| `drown.epk` | pass `drown_epk_pass0.mat` |
| `maven_orb_phase.epk` | **8 bone→pet bindings**, no render pass: `R_orb_small_1`→`maven_orb_phase_01.pet`, `R_orb_large_pt,grp_head`→`…_large.pet`, `R_orb_small_2/3`→`…_tiny.pet`, and the same three on the left (`L_orb_small_1`, `L_orb_large`, `L_orb_small_2/3`) — the boss carries **8 orbiting orbs** |

### 7.3 `thetangle/pet/` — 81 (selected; full table in the JSON)

Colour/material evidence, grouped by how it reads on screen:

| Look | `.pet` | materials |
|---|---|---|
| **Blue-white lightning core** | `body_lightning`, `death_shock`, `aoe_idle`, `focus_nuke_cyl`, `influence_sparks`, `focus_beam_lightning_end` | `Tangled/Tex/lightning_sphere02.mat`, `lightningConnection.mat`, `lightning_projected.mat`, `lightning_vert.mat`, `lightning_trees.mat`, `thd_bolts.mat` |
| **Cyan/azure impact** | `on_act_orb`, `on_act_orb_01`, `on_act_beam`, `mega_beam_orb_ptemit`, `mega_orb_start/end` | `azure_impact.mat`, `blue_grad_core.mat`, `blue_lens_flare_fire.mat`, `distortiony_sphere.mat`, `air_app*.mat` |
| **Distortion / refraction only** | `focus_beam_end`, and most emitters in `death_ptemit`, `focus_beam_explode_ptemit` | `distortion/caustics.mat`, `shim_Rad2.mat`, `warp_cirlce_3d.mat`, `zoom_*` |
| **Telegraph rings** | `aoe_shock`, `aoe_shock_01`, `focus_pulse`, `influence_wave`, `pizza_wave_ptemit` | `ring_01.mat`, `ring_03.mat`, `influence_ringwave.mat`, `flash_ring.mat`, `pulse_ring.mat`, `aoe_ring.mat`, `flash_ring.mat` |
| **Green/teal wisps & spores** | `wisps`, `wisps_cyl`, `env_box` | `neural_wisp_green.mat`, `tangled_spores.mat` (plus `sparkling.mat`) |
| **Blood on melee** | `melee_01`, `melee_02`, `fodder3_melee`, `fodder3_melee_01` | `melee_cleave.mat`, `sweep_01_shimmer.mat`, `sweep_01_shock.mat`, `blood_cleave_02.mat` |
| **Beam body** | `beam_blast_01`, `fusion_charge_ptemit`, `fusion_hit_ptemit` | `beam.mat`, `beamCore.mat`, `beam_flash.mat`, `beam_swipe.mat`, `beamCore_01.mat`, `tube_dark.mat`, `wave.mat` |
| **Tentacle slam** | `tentacle_slam_shock`, `tentacle_slam_box`, `tentacle_slam_box_01`, `tentacle_slam_grd_disturb`, `tentacle_travel_01`, `line_slam_01/02/large` | `smoke_shockwave_01.mat`, `wisp_kickup.mat`, `rock_debris.mat`, `line_crk.mat`, `shockGRD_static.mat`, `tentacle_impact_01.mat`, `debris.mat` |
| **Orbs / spheres** | `maven_orb_hit`, `maven_boss_hit`, `maven_idle`, `maven_cyl_axis` | `sphere_cosmic.mat`, `sphere_power.mat`, `packed_space.mat`, `maven_sparks.mat`, `xy_ring*.mat`, `ring_rays.mat` |

`wisps.pet` has a single emitter with `particle_duration 10` (the longest-lived particle in the family) — the arena
ambient. `emerge_lightning`, `dash_lightning`, `focus_beam_lightning_idle`, `beam_sparks` are single-emitter
`AlphaTest` "electric ribbon" effects (`lightning_projected.mat`, duration 0.125 s) — the thin arcs that trail the
attacks.

### 7.4 `tangled_minions/` — 3 `.epk`, 15 `.pet`, 15 `.ao`, 3 `.trl`

Fodder VFX. `.epk`: `body_idle` (pass only), `fodder2_body_idle` (pass only), `tangled2_arc_cast` (pass +
`arc_cast_small.pet` on `grp_head`). Notable `.ao`: `death_explode`, `small_death_explode`, `small_jelly_emerge`
(played by `ConsumeFodder2`'s flying `Emerge` via `effect_detached`), `lightning_beam` / `…_small` /
`…_impact`, `fodder_4_proj` + `_01../_05` (six identical projectile `.ao`, `rig.amd` shared) and
`fodder_4_proj_on_hit`, `zap_impact`. Materials stay in the same blue palette
(`lightning_ring`, `lightning_sphere02`, `dark_Lightning`, `sparkling`, `shockwave_aoe`, `air_shockwave`).

### 7.5 `touching_tentacle_orb/` — 4 `.epk`, 12 `.pet`, 7 `.ao`

The stalker orb / orb-marker set:

| File | Contents (read-in-build) |
|---|---|
| `epks/bodyfx.epk` | binds `pets/bodyfx/frameupper.pet` to bone `frameupper` |
| `epks/debuff_lightning_buff_speed.epk` | `pets/debuff_lightning_buff_speed/body_lines.pet` on `grp_*,frameupper` + **two** `TrailEffect` bindings on `grp_*_shoulder` and `grp_*_hand` → `body_lines.trl`; attaches `debuff_lightning_buff_speed_audio.ao` |
| `epks/affected_buff.epk` | `textures/affected_buff_skin.mat` pass + `pets/affected_buff/line.pet` on `grp_*`; attaches `affected_buff_audio.ao` |
| `epks/spellcast_buildup.epk` | `spellcast_buildup_epk_pass0.mat` + `AttachedObject "<lock>" spellcast_buildup.ao` |
| `sml_portal.ao` | `emerge`, `idle`, `vanish` — this is what `ConsumePhantasmDaemon.act` drives |
| `blob_explosion.ao` | `once` (`blob_explosion/explosion.amd`) |
| `spellcast_buildup.ao` | `once` |
| `lightning_grd.ao` | `fadeout` / `fadein` / `loop` |
| `debuff_lightning_buff_speed_orb.ao` | `orb_appear`, `orb_finish` (sounds) + `orb_idle` (particles) |
| `epks/affected_buff_audio.ao` / `epks/debuff_lightning_buff_speed_audio.ao` | sound-only |

Materials here are the dark "consumed" set: `blackholec.mat`, `blackhole_ring2.mat`, `emerge_port_suckin.mat`,
`spiral_suckin2.mat`, `biofilm_S.mat`, `biofilm_soft_S.mat`, `tentacle.mat`, `orb_charges_core.mat`,
`middle_detail_dark2.mat`, `warpWave.mat`, `zoom_distort_2.mat` — plus `lightning_sphere02.mat` for the crackle.
This reads as **a black hole with a violet-black tentacle pulled through it**, which is what the stalker orbs and the
"being consumed" moments look like (inferred from material names only).

---

## 8. Findings an implementer should not have to rediscover

1. **`.ao` `t_end` is not clip length.** Clip lengths live in the `.amd` under `Art/…`, which is not text in the
   GGPK. Any table that needs "the animation is N seconds" needs the `.amd` or a live capture.
2. **`emit_colour` is white.** Recolouring a skill is a material change, not an emitter change.
3. **`ConsumeBossTentacle.ot` is damage-immune by construction** (`base_deal_no_damage = 1`, all `.act` actions alias
   the underground idle) and self-deletes after 10 s or on `end_epic_slam_01`/`end_attack_0x`. Treat it as a timed
   prop, not a minion.
4. **The stalker orb has no art of its own** — `ConsumeBossStalkerOrb.act` animates `TheTangle/ao/chasing_orb.ao`.
   Its 60 s `DiesAfterTime` is commented out in this build.
5. **The Eater's death burst is the Exarch's effect** (`CleansingFire/epk/boss_death.epk`), used on both
   `on_event_adddeathepk` and `on_spawned_dead`.
6. **`beam_uber_01` is a `view_of "beam_01"` with `view_exclude_event = "StandardEvent"`** — the uber beam is not a
   separate authored clip.
7. **`entrance_idle_01` and `pizza_spin_stunned_end_01` have no `.ao` entries at all**, and `pizza_spin_loop_01` has
   sound only. That is the state of the build, not a gap in extraction (every section of a 73 KB `.ao` was parsed).
8. **The generic ActionTypes do not resolve to `.act` keys.** `GeometrySpell`/`GeometryTrigger`/`EmptyActionSpell`/
   `SpawnObject`/`GeometryAttack` cover 30 of 32 granted effects and appear in no `.act` here; only `Melee` matches.
   Skill→clip mapping for those 30 is inference until confirmed live.

## 9. Provenance of every claim

| Claim class | Where it came from |
|---|---|
| clip names, `then` chains, stance blocks, inline `effect "…" "animate"` | `ConsumeBoss.act` and the other 8 `.act` files, transcribed verbatim |
| event times/names, particle/trail/sound bindings, `Melee` hitbox numbers | the `.ao` JSON `animations` blocks (all sections parsed) |
| states, actors, `Functions`, preloads, lifecycle handlers | `.ot` blocks, transcribed verbatim |
| bone→pet bindings, render passes, attached objects | `.epk` |
| materials, blend modes, durations, emit colours | `.pet` emitter blocks |
| skill names, `ActionType.Id`, stances | `data/eater-skills.json` (sibling doc, client tables) |
| skill → clip, colour words ("blue-white", "violet-black") | **inferred**, reasoning stated per row |

Raw extraction kept at `F:/LocalExile-RE-Database/Tools/re/out/eater_ggpk/` (254 files + the three parser scripts
`_parse_ao.py`, `_sum_ao.py`, `_gen_json.py` and their `_ao_summary.txt` / `_fx_summary.txt` / `_pet_table.py`
outputs, so every number above can be re-derived without re-reading the GGPK).
