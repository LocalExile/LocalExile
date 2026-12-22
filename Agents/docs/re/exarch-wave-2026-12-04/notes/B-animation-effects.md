# B — Animation tables and VFX assets of **The Searing Exarch** (CleansingBoss)

Boss internal path: `Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss`
Client: Path of Exile 3.29.3c, `F:/LxClient/Content.ggpk`, read **read-only** through
`F:/LocalExile-RE-Database/scripts/re/ggdump` (`dotnet run --project scripts/re/ggdump -- Client <out> …`).
`.act` / `.ao` / `.ot` / `.epk` / `.pet` / `.trl` / `.env` / `.dgr` / `.arm` / `.tsi` are all **UTF-16LE**
(`.act` starts `FF FE 61 00 6E 00 69 00 …` = `animated_object`). Nothing in this note was produced by
running the game; every number is transcribed from an extracted file.

Machine-readable companions in `data/`:

| file | what |
|---|---|
| [`exarch-act.json`](../data/exarch-act.json) | 6 `.act` files, full verbatim text |
| [`exarch-ao.json`](../data/exarch-ao.json) | 62 `.ao` files: every section, every clip, every event with `time` / `position` / `filename` / `bone_*`, `melee_data`, sockets, bone groups, `AttachedAnimatedObject` |
| [`exarch-ot.json`](../data/exarch-ot.json) | 17 `.ot` files, full verbatim text |
| [`exarch-granted-effects-chain.json`](../data/exarch-granted-effects-chain.json) | the `GrantedEffects → Animation (slot) → ActiveSkills → ActionTypes` rows in §11, plus `MonsterVarieties` 9588 and `monster_stances` 47, all verbatim from `data/client.db` |
| [`_parse_ao.py`](../data/_parse_ao.py) · [`_gen_json.py`](../data/_gen_json.py) | the parser used (section = tab-indented block name above an `animations = '[ … ]'` blob; the blob is JSON) |

**Evidence grading used throughout**

- **read-in-build** — a string, time, dimension or path transcribed verbatim from an extracted file, or a
  numeric row read out of `data/client.db` (`GrantedEffects`, `Animation`, `ActiveSkills`, `ActionTypes`,
  `MonsterVarieties`, `monster_stances`, `monster_stance_clips`). No interpretation added.
- **inferred** — a link I reasoned to (e.g. "this slot serves that ActionType"). The reasoning is always given.
- **not-established** — the file text does not say it and I did not find the caller.

Nothing below is a guessed clip name, bone name or time. Where a name is absent from the text, the note says so.

---

## 1. What was extracted

| Listing (`ggdump list`) | Paths |
|---|---|
| `^metadata/monsters/atlasinvaders/cleansingmonsters/` | **40** (28 top-level + 12 under `attachments/`: 7 `cleansingboss/`, 5 `cleansingfodder1/`); by extension **15 `.ot`, 18 `.ao`, 6 `.act`, 1 `.mat`** |
| `Metadata/Monsters/AtlasInvaders/AtlasInvaderBossBase.ot` + `AtlasInvaderMonsterBase.ot` | **2** |
| `^metadata/effects/spells/monsters_effects/atlasofworldsbosses/` | **5 123** |
| … filter `cleansing` | **178** = `cleansingfire/` **124** + `cleansingfodder_minions/` **54** |
| `primordialboss3` (arena) | **9** terrain + **2** `.env` + **2** minimap |

Extracted into `F:/LocalExile-RE-Database/Tools/re/out/exarch_ggpk/` — **233 files, 2 MB**
= 231 under `metadata/` + 2 under `minimap/` (`extract finished: 220 written` for monsters+effects,
`13 written` for terrain; `extract-errors.tsv` is 0 bytes — an artefact, not a failure).

> The internal name is **not** `CleansingBoss`-in-a-`CleansingBoss/`-dir. The directory is
> `cleansingmonsters/` and the files are flat: `cleansingboss.act`, `cleansingboss.ao`,
> `cleansingboss.ot`, and a bit-identical copy `cleansingbossgauntlet.ot`.
> **`CleansingBoss.ot` and `CleansingBossGauntlet.ot` are byte-identical** —
> `md5 169b439a7d0a1cf4fbd8dac893ca19e9` for both, 7 766 bytes, `identical text: True 3792 3792` (read-in-build).
> The "gauntlet" variant therefore carries no separate effect set in the client; the difference, if any,
> is server-side row selection only.

---

## 2. `CleansingBoss.act` — verbatim

`metadata/monsters/atlasinvaders/cleansingmonsters/cleansingboss.act`, **4 744 bytes**. Full text, every
`subanim` / `subanim_continue` / `effect` clause kept:

```
animated_object "Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss.ao"
{
	Idle = "idle_01" subanim_continue "Metadata/Monsters/AtlasInvaders/CleansingMonsters/attachments/CleansingBoss/TheCleansingFireRobe.ao" "idle_01";
	Run = "run_01" subanim_continue "Metadata/Monsters/AtlasInvaders/CleansingMonsters/attachments/CleansingBoss/TheCleansingFireRobe.ao" "idle_01";

	TakeHit = "flinch_small_01" subanim_continue "Metadata/Monsters/AtlasInvaders/CleansingMonsters/attachments/CleansingBoss/TheCleansingFireRobe.ao" "idle_01";

	Death = "death_01" subanim "Metadata/Monsters/AtlasInvaders/CleansingMonsters/attachments/CleansingBoss/TheCleansingFireRobe.ao" "death_01" effect "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/CleansingFire/ao/on_act_death.ao" "animate";

	Melee = "attack_01";
		then "attack_02";
	SpellProjectileFire = "bug_barrage_01" effect "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/CleansingFire/ao/on_act_bug_barrage.ao" "animate";
	SpellAreaOfEffectFire = "lantern_01" effect "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/CleansingFire/ao/on_act_lantern.ao" "animate";
	SpellProjectileUpwardFire = "summon_flame_wall_01" effect "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/CleansingFire/ao/on_act_flamewall.ao" "animate";
	SpellProjectileUpwardCold = "push_flame_wall_01" effect "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/CleansingFire/ao/onact_push_flamewall.ao" "animate";
	DodgeForward = "dash_01";
	ChargeStart = "teleport_start_01";
	Charge = "teleport_01" subanim_continue "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/CleansingFire/ao/on_act_teleport_idle.ao" "idle";
	ChargeEnd = "teleport_end_01" subanim "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/CleansingFire/ao/on_act_teleport_idle.ao" "end";

	stance stance2
	{
		Idle = "idle_intro_01" subanim "Metadata/Monsters/AtlasInvaders/CleansingMonsters/attachments/CleansingBoss/TheCleansingFireRobe.ao" "emerge_01";
		ChangeToStance1 = "emerge_01" subanim "Metadata/Monsters/AtlasInvaders/CleansingMonsters/attachments/CleansingBoss/TheCleansingFireRobe.ao" "emerge_01" effect "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/CleansingFire/ao/on_act_emerge_01.ao" "animate";
	}
}
movement_speed 400
action_set monster
```

### 2.1 Slot → clip → attached effect → skill

| scope | slot (`.act`) | clip(s) | attached rig effect (`subanim*`) | inline `.ao` `"animate"` | which skill it plausibly serves | grade |
|---|---|---|---|---|---|---|
| root | `Idle` | `idle_01` | `TheCleansingFireRobe.ao` `idle_01` (continue) | — | idle loop | read (slot=clip) / inferred (skill) |
| root | `Run` | `run_01` | `TheCleansingFireRobe.ao` `idle_01` (continue) | — | walk | read / inferred |
| root | `TakeHit` | `flinch_small_01` | `TheCleansingFireRobe.ao` `idle_01` (continue) | — | flinch | read / inferred |
| root | `Death` | `death_01` | `TheCleansingFireRobe.ao` `death_01` (**replace**) | `CleansingFire/ao/on_act_death.ao` | death, incl. the ground rune slam | read |
| root | `Melee` | `attack_01` → `attack_02` | — | — | two-hit scythe combo | read (slot name = `ActionType Melee`) |
| root | `SpellProjectileFire` | `bug_barrage_01` | — | `…/ao/on_act_bug_barrage.ao` | the projectile "bug" barrage | read |
| root | `SpellAreaOfEffectFire` | `lantern_01` | — | `…/ao/on_act_lantern.ao` | the lantern / ring-of-fire AoE cast | read |
| root | `SpellProjectileUpwardFire` | `summon_flame_wall_01` | — | `…/ao/on_act_flamewall.ao` | **summon** the moving flame wall | read (slot) + inferred (which of the two walls) |
| root | `SpellProjectileUpwardCold` | `push_flame_wall_01` | — | `…/ao/onact_push_flamewall.ao` | **push/shove** the moving flame wall = `PushMovingFlameWall`; the `Cold` in the slot name is decorative (both wall slots are `ProjectileUpward`) | read — `GrantedEffects` 12183, `Animation` → `SpellProjectileUpwardCold` (§11.1) |
| root | `DodgeForward` | `dash_01` | — | — | dash | read / inferred |
| root | `ChargeStart` | `teleport_start_01` | — | — | teleport wind-up | inferred |
| root | `Charge` | `teleport_01` | `…/on_act_teleport_idle.ao` `idle` (continue) | — | the blink itself, streaming | inferred |
| root | `ChargeEnd` | `teleport_end_01` | `…/on_act_teleport_idle.ao` `end` (**replace**) | — | teleport land | inferred |
| **stance2** | `Idle` | `idle_intro_01` | `TheCleansingFireRobe.ao` `emerge_01` | — | the pre-fight crouch/emerge idle | read |
| **stance2** | `ChangeToStance1` | `emerge_01` | `TheCleansingFireRobe.ao` `emerge_01` | `…/ao/on_act_emerge_01.ao` | the emerge/reveal, then fight starts | read |

`movement_speed 400` (the Eater's was `600`), `action_set monster`.

**Two `.act` slots carry no `effect` clause** even though their clips have VFX (the VFX comes from the
`ParticleEffects` / `TrailsEffects` sections of the `.ao` instead): `Melee` and `DodgeForward`.

**Three clips exist in the `.ao` but are named by no `.act` slot**: `lantern_start_01`, `lantern_end_01`,
`teleport_01` — they appear only under `SoundEvents` (§7.4). `lantern_start_01` / `lantern_end_01` are the
bookends of the lantern cast and are most likely driven by a separate lantern entity's `.ot`, not by the boss
(`not-established`: no extracted file names the caller).

---

## 3. The stance blocks — the important part

The boss has **exactly two stances**: the implicit root (stance 1) and `stance2`. There is **no**
`ChangeToStance3` and no `stance3` block anywhere in the file — unlike the Eater, whose third stance
(`pizza_spin_loop_01`) is where the ultimate lives. The Exarch's whole rotation is played from stance 1.

```
	stance stance2
	{
		Idle = "idle_intro_01" subanim "…/TheCleansingFireRobe.ao" "emerge_01";
		ChangeToStance1 = "emerge_01" subanim "…/TheCleansingFireRobe.ao" "emerge_01" effect "…/on_act_emerge_01.ao" "animate";
	}
```

Read-in-build facts about it:

1. **`stance2` is the spawn stance, and that is a table field, not an inference.**
   `MonsterVarieties` row 9588 has `Stance = "stance2"` verbatim (§11.6) — the boss is *placed* in stance2.
   The client side agrees: `CleansingBoss.ot` has
   `create_stance2 = { AddAttached( '…/CleansingFire/ao/on_act_idle_intro_01.ao', <root> ); }`
   — the moment the actor is created in stance2 the intro-loop effect is attached — and
   `on_start_ChangeToStance1 = { DetachAllOfType( '…/on_act_idle_intro_01.ao' ); }`
   removes it the moment it leaves. Both are read-in-build.
2. **stance2 has only two slots**: an idle and the exit. The Exarch cannot return to stance2 — nothing in the
   root block names `ChangeToStance2`. Leaving is one-way.
3. The transition cost is `emerge_01` (a clip that only has sound events, §7.4: `VO_Emerge` at 1.731 s) plus
   the rig effect `on_act_emerge_01.ao` (5 particles + 9 trails, §7.6).
4. `Actor { basic_action = "ChangeToStance1" }` in the `.ot` (verbatim, §8) — the actor's default action *is*
   the stance-1 entry, so any state that needs "be in the normal stance" issues `ChangeToStance1`.

---

## 4. `CleansingBoss.ao` — structure

`metadata/monsters/atlasinvaders/cleansingmonsters/cleansingboss.ao`, **70 622 bytes**, 1 291 lines,
`version 3`, `extends "Metadata/Parent"`. Controller model:

```
AnimationController
{
	metadata = "Art/Models/MONSTERS/TheCleansingFireBoss/rig.amd"
```

There is **no `view_of` / `view_name`** pair anywhere in this file (the Eater's `.ao` had
`view_of "beam_01" → view_name "beam_uber_01"`; the Exarch has nothing equivalent) — checked by substring
search over the whole file: `view_of present: False`.

Five sections, with the clip count each carries:

| section | clips | clip names |
|---|---|---|
| `AnimationController` | 8 | `bug_barrage_01`, `dash_01`, `death_01`, `lantern_01`, `push_flame_wall_01`, `summon_flame_wall_01`, `teleport_end_01`, `teleport_start_01` |
| `Melee` | 2 | `attack_01`, `attack_02` |
| `ParticleEffects` | 3 | `attack_01`, `attack_02`, `dash_01` |
| `SoundEvents` | 18 | `attack_01`, `attack_02`, `bug_barrage_01`, `dash_01`, `death_01`, `emerge_01`, `flinch_small_01`, `idle_01`, `idle_intro_01`, `lantern_01`, `lantern_end_01`, `lantern_start_01`, `push_flame_wall_01`, `run_01`, `summon_flame_wall_01`, `teleport_01`, `teleport_end_01`, `teleport_start_01` |
| `TrailsEffects` | 1 | `dash_01` |

Plus the non-`animations` blocks `ClientAnimationController`, `SkinMesh`, `BoneGroups`,
`AttachedAnimatedObject` (§9). **There is no `ScreenShake`, no `DecalEvents`, no `Lights`, no
`VolumetricEffects` in the boss's own `.ao`** (checked: `'ScreenShake' in sections == False`).

> **Clips with sound only, no markers, no VFX:** `idle_01`, `run_01`, `flinch_small_01`, `emerge_01`,
> `idle_intro_01`, `teleport_01`, `lantern_start_01`, `lantern_end_01`. That is normal, not missing data —
> the animation itself lives in `rig.amd`, which is **not** a text file in the GGPK.

---

## 5. `AnimationController` — named markers with times (read-in-build)

`t` is seconds from clip start. `t_end` is the **last event's** time, not the clip length.

| clip | t_end | markers (t → name) |
|---|---|---|
| `bug_barrage_01` | 3.5661 | 0.5000 `start_face` (data `"200 0"`) · **42 × `contact` at 1.5000 → 3.5500 in 0.05 steps** · 3.5661 `end_face` |
| `dash_01` | 0.8333 | 0.3333 `leave_ground` · 0.5065 `contact` · 0.8333 `hit_ground` |
| `death_01` | 4.0023 | 3.5363 `actionframe` · 4.0023 `adddeathepk` |
| `lantern_01` | 5.1125 | 5.1125 `contact` |
| `push_flame_wall_01` | 1.1610 | 1.1610 `contact` |
| `summon_flame_wall_01` | 1.4228 | 0.0000 `start_face` (data `"0 0"`) · 1.3996 `end_face` · 1.4228 `contact` |
| `teleport_start_01` | 0.9167 | 0.9167 `contact` |
| `teleport_end_01` | 0.0000 | 0.0000 `contact` |

### 5.1 The `bug_barrage_01` contact sweep — the cleanest read on that attack

The 42 `contact` markers are **not** one point fired 42 times. They alternate between two lateral
positions and march forward in −Z, 0.05 s apart:

- count **42**, first `t = 1.5000`, last `t = 3.5500` → span **2.0500 s**, **20.5 spawns/second**
- **two clusters of 21**, alternating every 0.05 s:
  - left (x ≈ −33): `t 1.500 … 3.500`, `z −256.44 → −268.87`, `y ≈ +18.0 → +15.7`
  - right (x ≈ +45): `t 1.550 … 3.550`, `z −263.41 → −277.38`, `y ≈ −5.0 → −5.9`
- first four, verbatim coordinates:
  `1.5000 [-32.93, 17.99, -256.44]`, `1.5500 [44.66, -4.96, -263.41]`,
  `1.6000 [-32.97, 17.95, -256.66]`, `1.6500 [44.67, -4.98, -263.71]`
- last: `3.5500 [45.30, -5.89, -277.38]`

So the barrage emits from **two muzzles that alternate** (the two shoulders/hands — the left one is ~18 units
higher, the right one ~5 units lower, ~78 units apart laterally) and the whole stream **travels forward**
≈ 12–14 units in −Z across the 2 s. Read-in-build: alternate two positions, 20.5/s, 2.05 s.
The `start_face` `data "200 0"` is the turn-to-face bound, same field the other clips use.

### 5.2 `death_01` — why the death has two VFX moments

`actionframe` at **3.5363 s** and `adddeathepk` at **4.0023 s**. Those two names are consumed verbatim by
`CleansingBoss.ot`:

```
	Animated
	{
		on_event_actionframe_for_death_01 = { PlayEffect( '…/CleansingFire/ao/action_frame.ao' ); }
		on_event_adddeathepk_for_death_01 = { AddEffectPack( '…/CleansingFire/epk/boss_death.epk' ); }
	}
```

→ the anim frame at 3.5363 s spawns the `action_frame.ao` mesh effect, and 0.466 s later the `boss_death.epk`
render-pass swap is applied. Both are **read-in-build** (marker name == handler name).

---

## 6. `Melee` section — the actual hit geometry (read-in-build)

This is the part the Eater's `.ao` did not have, and it is fully specified here.

### `attack_01`

```
"melee_data": {
  "damage_patterns": [{
    "shape": "Cone",
    "key_frames": [[0.3743019998073578, 0.0], [0.463687002658844, 1.0]],
    "direction": "Right",
    "width": 23.121000289916993,
    "angle": 2.9496099948883058,
    "length": 219.6529998779297
  }]
}
```

- shape **Cone**, `direction "Right"`, half-angle **2.9496 rad ≈ 169.0°** → a ~338° cone, i.e. effectively a
  full swing circle minus a notch; range **219.65** units; `width 23.12`.
- active window: ramps `0` at **0.3743 s** → `1` at **0.4637 s**, so a **89 ms** damage ramp starting 0.374 s in.

### `attack_02` (the `then` clip)

```
"damage_patterns": [
  { "shape": "Rectangle", "key_frames": [[0.27374300360679629, 0.0], [0.3016760051250458, 1.0]],
    "rotation":  0.3316130042076111, "width": 180.0, "length": 240.0, "local_offset": [-31.0, 0.0] },
  { "shape": "Rectangle", "key_frames": [[0.5029240250587463, 0.0], [0.5380120277404785, 1.0]],
    "rotation": -0.3316130042076111, "width": 180.0, "length": 240.0, "local_offset": [ 31.0, 0.0] }
]
```

- **two rectangles**, mirror images (`rotation ±0.331613 rad = ±19.0°`), each **180 × 240** units, offset
  **∓31 / ±31** laterally → the second hit is a wide X-shaped cross-slash, not a thrust.
- active windows: **0.2737 → 0.3017 s** (28 ms) and **0.5029 → 0.5380 s** (35 ms) — two discrete hits,
  0.23 s apart. A `Melee` action therefore lands **3** damage windows total (1 cone + 2 rectangles).

The same units appear in the sockets (`aux_melee` at `0 0 -260.489`), so 240 units ≈ 2.4 m of reach — a
melee boss that hits at range ≈ 2.2–2.4 m.

---

## 7. The VFX each clip actually plays

All rows read-in-build; the "what it probably is" column is inferred.

### 7.1 `ParticleEffects`

| clip | t | `.pet` | bone_group |
|---|---|---|---|
| `attack_01` | 0.5756 | `pet/melee_attack_01.pet` | `melee` |
| `attack_02` | 0.6010 | `pet/melee_attack_02.pet` | `melee` |
| `attack_02` | 1.0723 | `pet/melee_attack_02_01.pet` | `melee` |
| `dash_01` | 0.4901 | `pet/melee_attack_02.pet` | `grp_melee_01` |

Note `dash_01` reuses the `melee_attack_02` particle — the dash is a *scythe sweep while moving*, not a
separate effect. Only 3 clips carry bone particles; every big attack's visual is delivered by the separate
`on_act_*.ao` attached from the `.act` (§7.5).

### 7.2 `TrailsEffects`

| clip | t | `.trl` | bone_group |
|---|---|---|---|
| `dash_01` | 0.3432 | `pet/dash.trl` | `grp_R_Arm` |
| `dash_01` | 0.3432 | `pet/dash.trl` | `grp_L_Arm` |
| `dash_01` | 0.3439 | `pet/dash.trl` | `grp_R_Arm_01` |
| `dash_01` | 0.3439 | `pet/dash.trl` | `grp_L_Arm_01` |

Four trails = both weapon arms × both hand groups; the dash trails the blades, not the body.

### 7.3 `AttachedAnimatedObject` (gear permanently bound to bones)

```
AttachedAnimatedObject
{
	attached_object = "aux_hanger_jntBnd Metadata/Monsters/AtlasInvaders/CleansingMonsters/attachments/CleansingBoss/TheCleansingFireHanger.ao"
	attached_object = "aux_weapon_jntBnd Art/Models/MONSTERS/TheCleansingFireBoss/attachments/weapon/TCFBHanger.fmt"
	attached_object = "spine_1_jntBnd Metadata/Monsters/AtlasInvaders/CleansingMonsters/attachments/CleansingBoss/TheCleansingFireBelts.ao"
	attached_object = "aux_back_sigil_jntBnd Metadata/Monsters/AtlasInvaders/CleansingMonsters/attachments/CleansingBoss/TheCleansingFireBackSigil.ao"
	attached_object = "aux_front_sigil_jntBnd Metadata/Monsters/AtlasInvaders/CleansingMonsters/attachments/CleansingBoss/TheCleansingFireFrontSigil.ao"
	attached_object = "hip_jntBnd Metadata/Monsters/AtlasInvaders/CleansingMonsters/attachments/CleansingBoss/TheCleansingFireRobe.ao"
}
```

The two **sigils** (front and back) and the **robe** are separate `.ao` rigs, which is why every `.act`
slot spends a `subanim` / `subanim_continue` clause on the robe: the robe has to be told `idle_01` or
`death_01` independently. `subanim_continue` = "play alongside, do not wait"; `subanim` (used on `Death`,
`ChargeEnd`, `stance2/Idle`, `ChangeToStance1`) = "wait for it too".

### 7.4 `SoundEvents` — full voice / foley inventory

Every event path is under `Audio/Sound Effects/MonsterSounds/ScarsOfTheAtlas/Boss/CleansingFire/` and splits
into `Foley/` and `VO/` plus `Effects/`. Counts over all 18 clips:

| count | file | class |
|---|---|---|
| 15 | `Foley/CapeReg` | cloth |
| 12 | `Foley/CapeFast` | cloth |
| 9 | `Foley/ClothShort` | cloth |
| 8 | `Foley/ClothLong` | cloth |
| 3 | `Foley/SctyheSwishOpen` | weapon (note the shipped typo `Sctyhe`) |
| 2 | `Foley/ScytheSwish1`, `Foley/CapeShort`, `Foley/WeaponDrop`, `VO/VO_BreathIdle`, `VO/VO_Breath` | |
| 1 each | `Foley/ScytheSwish2A`, `Foley/ScytheSwish2B`, `Foley/ScytheSwishDash`, `Foley/BodyDrop`, `VO/VO_Attack1`, `VO/VO_Attack2`, `VO/VO_AttackLong1`, `VO/VO_AttackShort`, `VO/VO_DeathScream`, `VO/VO_Emerge`, `VO/VO_Flinch` | |
| 1 each | `Effects/FX_Dash`, `Effects/FX_Chase` | |

Per-clip timings worth keeping (t, bone):

- `attack_01`: `ClothLong` 0.000 `root_jntBnd` · `VO_Attack1` **0.243** `head_jntBnd` · `ScytheSwish1` 0.279 `aux_weapon_jntBnd` · `CapeReg` 0.466
- `attack_02`: `ScytheSwish2A` 0.418 · `VO_Attack2` **0.473** · `CapeFast` 0.567 · `ScytheSwish2B` 0.856 · `CapeFast` 0.929 · `CapeReg` 1.078
- `bug_barrage_01`: `VO_AttackLong1` **1.160** · `SctyheSwishOpen` 1.418 `R_wrist_jntBnd` · `ClothLong` 1.500 · last cloth 3.633
- `dash_01`: `FX_Dash` 0.315 · `ScytheSwishDash` 0.329 · `VO_AttackShort` **0.558**
- `death_01`: `WeaponDrop` **0.302** `R_Weapon` and again 0.524 · `VO_DeathScream` **2.977** `L_wrist_jntBnd` · `BodyDrop` 3.854 `chest_jntBnd`
- `emerge_01`: `VO_Emerge` **1.731** `head_jntBnd` (this is the reveal shout)
- `lantern_01`: `ClothLong` 0.322 · last two `CapeReg` at 4.765 / 4.825 → the cast is ~5 s of arm holding
- `summon_flame_wall_01`: `ClothLong` 0.536 · `SctyheSwishOpen` 1.160 `R_elbow_Twist_jntBnd_3`
- `teleport_start_01`: `CapeReg` 0.269 · `CapeFast` 0.988 · `SctyheSwishOpen` 1.446 `aux_weapon_jntBnd` · `CapeFast` 1.507

**The boss has no `.ogg` in the GGPK.** All audio is FMOD *event names*; the sound banks live in the client's
`FMOD/` asset folder beside the GGPK (this machine's `F:\LxClient` has no `FMOD` directory), so no waveform
can be inspected — `not-established` at the sample level, `read-in-build` at the event-name level.

### 7.5 The `on_act_*` rig effects the `.act` attaches (each its own `.ao`)

| file (under `…/AtlasofWorldsBosses/CleansingFire/ao/`) | clip used | contents (read-in-build) | max t |
|---|---|---|---|
| `on_act_bug_barrage.ao` | `animate` | 10 × `TrailsEffect[on_act_bug.trl]`; `ParticleEffect[on_act_start.pet, orb_01.pet, on_act_shockwave.pet]`; sound `FX_MortarStart, FX_BugRune, FX_BugEnd` | trails ≤0.880, particles ≤1.631, sound ≤**3.566** |
| `on_act_lantern.ao` | `animate` | `[on_act_lantern_rune.pet, on_act_lantern_emit.pet, lantern_sparks_emit.pet]`; sound `FX_Arms, FX_MegaCharge` | particles ≤**2.841**, sound ≤1.722 |
| `on_act_flamewall.ao` | `animate` | 9 × `flame_wall_fire.pet` + `summon_flamewall_flash.pet`; `TrailsEffect[flame_wall_on_act.trl]`; sound `FX_FlameStart, FX_FlameStartEnd` | particles ≤**1.436** |
| `onact_push_flamewall.ao` | `animate` | `[push_flamewall_charge.pet, shockwave.pet, wind_box.pet]`; `TrailsEffect[push_on_act.trl]`; sound `ThrowWall, WallStart, WallImpact` | particles ≤**1.145** |
| `on_act_death.ao` | `animate` (default) | `[death_grd_emit.pet, on_act_death_suck.pet, on_act_death_rune_slam.pet, on_act_death_shock.pet, death_box_emit.pet]`; sound `FX_DeathCharge, FX_DeathImpact` | particles ≤**3.833**, sound ≤3.494 |
| `on_act_emerge_01.ao` | `animate` (default) | `[emerge_energy.pet, entrance_box.pet, on_act_sparks.pet, emerge_01_rune.pet, emerge_poof.pet]`; 9 × `emerge_trail.trl`; sound `FX_Intro` | particles ≤**2.748**, trails ≤1.643, sound ≤1.567 |
| `on_act_idle_intro_01.ao` | `animate` (default) | 7 trails (`idle_intro_fat.trl` on groups `AAAA`/`BBBB`, `idle_intro.trl` on `A0`/`A1`/`A5`/`B0`/`B5`); `ParticleEffect[intro_idle.pet]` on `cyl_idle`; 2 × `IntroLoop` on `aux_A2_5`, `aux_A1_5` | all **0.000** (loop start) |
| `on_act_teleport_idle.ao` | `idle`, `start`, `end` | `idle`: `[teleport_idle.pet, plasma_teleport.pet ×2]`; `start`: `[teleport_start.pet]` — **no `end` clip is defined for particles**, the `end` clip only exists to be named by `ChargeEnd` | 0.001 |

The `on_act_idle_intro_01.ao` is attached to `<root>` (not a bone) and lives entirely on a 2-arm chain
skeleton (`aux_A1_0..5`, `aux_A2_0..5`, socket `aux_cyl` parent `root`, `translation "93.4898 0 -314.099"`).
That is the **floating ember-stream rig that hangs off the boss before the fight** — 7 trails drawn from the
two arms into a cylinder 3.14 m ahead of the root.

#### 7.5.1 Per-event times and bone groups of the three attack rigs (read-in-build)

`on_act_flamewall.ao` — note **every emitter is on a bone group literally named `lantern_fire`**, the same
word the AoE cast uses:

| t | what | bone_group |
|---|---|---|
| 0.372 | `TrailsEffect flame_wall_on_act.trl` | `lantern_fire` |
| 0.493 | sound `FX_FlameStart` | — |
| **0.537 / 0.620 / 0.732 / 0.805 / 0.898 / 0.968 / 1.058 / 1.126 / 1.216** | `flame_wall_fire.pet` ×9, one per segment | `lantern_fire` |
| 1.339 | sound `FX_FlameStartEnd` | — |
| 1.436 | `summon_flamewall_flash.pet` | `flash` |

→ the wall is **built segment by segment**, nine fire rings appearing 0.09–0.12 s apart over 0.68 s, then one
flash. That is the "wall grows outward from the caster" read.

`on_act_bug_barrage.ao`:

| t | what | bone_group |
|---|---|---|
| 0.774 | sound `FX_MortarStart` | — |
| 0.880 | `on_act_bug.trl ×10` (one per **`aux_curve_01 … aux_curve_09`**, `_04` twice) | per-curve |
| 0.880 | `on_act_start.pet` | `start_emit` |
| 1.043 | `orb_01.pet` | `front_emit` |
| 1.503 | sound `FX_BugRune` | — |
| 1.631 | `on_act_shockwave.pet` | `front_emit` |
| 3.566 | sound `FX_BugEnd` (== the clip's last marker, the `end_face`) | — |

The ten `aux_curve_NN` bones are a **fan of splines** in front of the boss — that is where the 42 alternating
muzzle positions of §5.1 are launched from.

`on_act_emerge_01.ao`:

| t | what | bone_group |
|---|---|---|
| 1.567 | sound `FX_Intro` | — |
| 1.643 | `emerge_trail.trl ×9` (`trail_01 … trail_09`) | per-trail |
| 1.809 | `emerge_energy.pet` | `energy` |
| 1.861 | `entrance_box.pet` | `box` |
| 1.862 | `on_act_sparks.pet` | `line` |
| 1.883 | `emerge_01_rune.pet` | `line_01` |
| 2.748 | `emerge_poof.pet` | `energy` |

### 7.6 Non-`on_act` effect assets in the same folder (all read-in-build)

| file | clips | payload |
|---|---|---|
| `flame_wall.ao` | `start`, `loop` (+ `view_of "loop" → "loop_moving"`) | `start`: `[flame_wall_start.pet]` + `Start.once.ogg`; `loop`: `[flame_wall_box.pet]` + `FireLoopMove, Start.once.ogg` |
| `lantern_explode.ao` | `animate` | `[slam_crater_PTEmit.pet, lantern_slam_01_cyl.pet, lantern_slam_cyl_01.pet]`, **`ScreenShake[1]`**, `FX_MegaImpact` |
| `maven_orb.ao` / `_01` / `_02` | `idle`, `impact`, `end` | `sun_orb_idle.pet` / `orb_explode.pet` / `orb_vanish.pet`; `OrbLoop+OrbStart.once.ogg` / `OrbImpact` / `OrbEnd` |
| `maven_zap.ao` | `animate` | `[maven_zap.pet, maven_cyl_axis.pet]` + `MavenZap` |
| `snake_rune.ao` | `idle_on`, `on`, `off` | `snake_rune_PTEmit.pet` / `snake_rune_fire.pet`; sound `LoopRune` / `StartTone+StartRune` / `EndRune` |
| `snakedebuffaudio.ao` | `animate` | `SnakeDebuff.loop.ogg` only (`extends "Metadata/Parent"` + `BaseAnimationEvents`) |
| `cleansing_wave.ao` | `animate` | `[influence_wave.pet, influence_sparks.pet]` + `CleansingInfluence` |
| `cleansing_wave_boss.ao` | `animate` | `[influence_wave_boss.pet]` + `CleansingInfluence` |
| `env_ash_embers.ao` | `animate` | `[env_ash_embers.pet]` — **the arena ambience; referenced by the area `.env`**, §13 |
| `arena_glow.ao` | `start` | `SoundEventType FX_GlowStart` only; skeleton `…/MBs/center_rune/rig.amd` |
| `spawn.ao` | `animate` | `[spawn_lineEmit.pet, spawn_grd_cyl.pet, spawn_cyl.pet]` + `SpawnMonster` (the minion spawn-in) |
| `teleport.ao` | `animate` | `[poof_ash.pet]` + `Teleport` (ash puff — note it is **`poof_ash`**, not plasma) |
| `bug_proj_01 … bug_proj_10` | `animate` | 10 numbered variants, each: marker `contact` at **0.750–0.755 s**, `TrailsEffect[bug_projectile.trl]`, sound `BugStart.once.ogg, BugLoop` — one `.ao` per barrage projectile index |
| `bug_impact.ao` | `animate` | `[bug_impact.pet]` + `BugImpact` (no marker, impact-only) |
| `boss_light.ao` | — | **only** `AnimationController { metadata "…/MBs/light/rig.amd"; default_animation "light_idle_on" }` + skeleton. **No `ParticleEffects`, no `TrailsEffects`, no `Lights` section.** The four clips `light_idle_on / light_on / light_off / light_idle_off` are named only by `CleansingBoss.ot`'s `Functions`; their content is bone animation inside `rig.amd`, which is not text in the GGPK. `not-established` what the light emitter is. |
| `action_frame.ao` | — | `extends "Metadata/FmtParent"`, `client { AnimatedRender { RenderPasses = … } }` — a **mesh/render-pass** file, not a particle file. This is what `on_event_actionframe_for_death_01` spawns. |

---

## 8. `CleansingBoss.ot` — verbatim

`metadata/monsters/atlasinvaders/cleansingmonsters/cleansingboss.ot`, **7 766 bytes**, 99 lines.

```
version 3
extends "Metadata/Monsters/AtlasInvaders/AtlasInvaderBossBase"

Actor
{
	basic_action = "ChangeToStance1"
	on_effect_event_end_face_for_SummonMovingFlameWall = { SetTargetLocation( GetLocation()+RotateLocation( [0, -25] ) ); }
}

StateMachine
{
	define_shared_state = "dialogue;"
}

BaseEvents
{
	on_construction_complete = { globals.cleansing_fire_boss = this; }
}



client
{
	Functions
	{
		CreateLightOn =
		{
			AddAttached( 'Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/CleansingFire/ao/boss_light.ao', aux_light_attach );
			PlayAnimationAttached( 'Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/CleansingFire/ao/boss_light.ao', light_idle_on );
		}

		TurnLightOn =
		{
			PlayAnimationAttached( 'Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/CleansingFire/ao/boss_light.ao', light_on );
			QueueAnimationAttached( 'Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/CleansingFire/ao/boss_light.ao', light_idle_on );
		}

		CreateLightOff =
		{
			AddAttached( 'Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/CleansingFire/ao/boss_light.ao', aux_light_attach );
			PlayAnimationAttached( 'Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/CleansingFire/ao/boss_light.ao', light_idle_off );
		}

		TurnLightOff =
		{
			PlayAnimationAttached( 'Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/CleansingFire/ao/boss_light.ao', light_off );
			QueueAnimationAttached( 'Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/CleansingFire/ao/boss_light.ao', light_idle_off );
		}
	}

	Life
	{
		on_death =
		{
			QueueTextAudio( CleansingFireDefeatedRandom , 'Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss');
		}
	}

	Actor
	{
		create_stance2 = { AddAttached( 'Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/CleansingFire/ao/on_act_idle_intro_01.ao', <root> ); }
		on_start_ChangeToStance1 = { DetachAllOfType( 'Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/CleansingFire/ao/on_act_idle_intro_01.ao' ); }

		on_start_CleansingFireWall =
		{
			QueueTextAudio( CleansingFireEpicMagicRandom , 'Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss');
			AddAttachedObjectToBones( 'Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/CleansingFire/ao/on_act_teleport_idle.ao', root_jntBnd, 2 );
		}

		on_end_or_destroy_CleansingFireWall = { DetachAllOfType( 'Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/CleansingFire/ao/on_act_teleport_idle.ao' ); }
	}

	Animated
	{
		on_event_actionframe_for_death_01 = { PlayEffect( 'Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/CleansingFire/ao/action_frame.ao' ); }
		on_event_adddeathepk_for_death_01 = { AddEffectPack( 'Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/CleansingFire/epk/boss_death.epk' ); }
	}

	Preload
	{
		preload_animated_object = "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/CleansingFire/ao/boss_light.ao"
		preload_animated_object = "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/CleansingFire/ao/on_act_idle_intro_01.ao"
		preload_animated_object = "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/CleansingFire/ao/on_act_teleport_idle.ao"
		preload_animated_object = "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/CleansingFire/ao/action_frame.ao"
		preload_epk = "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/CleansingFire/epk/boss_death.epk"
	}

	StateMachine
	{
		on_state_dialogue_1 = { QueueTextAudio( CleansingFireIntroRandom , 'Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss'); }
	}

	GlobalAudioParamEvents
	{
		life_percent_param = "CleansingFireLifePercentage"
	
		life_percent_is_boolean = true
	}
}
```

### 8.1 Reading the mechanism

- **`Actor.on_effect_event_end_face_for_SummonMovingFlameWall`** — the server-side action name
  `SummonMovingFlameWall` **equals an `ActionTypes.Id`** (row 1149, HASH16 8899). The handler fires at the *end
  of the turn-to-face* and does `SetTargetLocation( GetLocation() + RotateLocation( [0, -25] ) )`, i.e. puts the
  wall's anchor **25 units in front of** the boss. Read-in-build for the text, inferred for "this is what places
  the wall".
- **`client.Actor.on_start_CleansingFireWall`** — again an event whose suffix **equals `ActionTypes.Id`
  `CleansingFireWall`** (row 1148, HASH16 56418). It queues the epic-magic barks and does
  `AddAttachedObjectToBones( '…/on_act_teleport_idle.ao', root_jntBnd, 2 )` — it **attaches the teleport-streamer
  effect to `root_jntBnd` for the duration of the wall action**, together with a numeric argument `2`.
  The meaning of that `2` is **not-established** by text (the sibling call sites in the client use positional
  arg lists where later numbers are scales/indices; there is no local precedent in this file).
- **`create_stance2` / `on_start_ChangeToStance1`** — the stance2 intro loop is created on spawn and removed on
  exit (§3).
- **`globals.cleansing_fire_boss = this`** on construction: a global handle. Server-side data references it;
  no consumer is visible in the client text → `not-established` what the global is used for beyond existence.
- **`GlobalAudioParamEvents.life_percent_param = "CleansingFireLifePercentage"`, `life_percent_is_boolean = true`**
  — the FMOD parameter that crosses over when the boss drops below a life threshold; the *threshold* itself is
  not in the file, only that a boolean flip exists. This is the only life-gated audio cue in the boss.
- **Voice sets** are named, not path-resolved: `CleansingFireDefeatedRandom`, `CleansingFireEpicMagicRandom`,
  `CleansingFireIntroRandom`, plus the symbol `CleansingFireSpawnInEPK`. They are members of the
  `Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss` audio set (the second argument of
  `QueueTextAudio`). The actual `.ogg` lines are not in the GGPK text (only dialogue `.ogg` files are shipped;
  the boss barks come from the FMOD banks) → `not-established` which concrete line each random picks.

### 8.2 The inheritance chain

```
Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss.ot
  └─ AtlasInvaderBossBase.ot          (absolute)
       ├─ AtlasInvaderMonsterBase.ot (absolute)
       │    └─ Metadata/Monsters/Monster
       ├─ Metadata/Monsters/BossLight
       └─ Metadata/Monsters/BossLifeBar
```

`AtlasInvaderBossBase.ot`, 524 bytes, verbatim:

```
version 3
abstract
extends "Metadata/Monsters/AtlasInvaders/AtlasInvaderMonsterBase"
extends "Metadata/Monsters/BossLight"
extends "Metadata/Monsters/BossLifeBar"

Life
{
	corpse_usable = false
}

Stats
{
	set_additional_life_scaling_index = 8
}
```

`AtlasInvaderMonsterBase.ot`, 490 bytes, verbatim:

```
version 3
abstract
extends "Metadata/Monsters/Monster"

BaseEvents
{
	set_is_primordial_influenced = true
}

StateMachine
{
	define_shared_state = "visible;"
}

Stats
{
	map_related_item_drop_chance_+%_final_from_league = -70
}
```

Two things follow for animation work: the boss inherits the `visible;` state machine (so it can be
`DisableRendering()`-ed / `EnableRendering()`-ed like the minions), and `set_additional_life_scaling_index = 8`
lives on the shared *boss* base — it is not an Exarch-specific number.

The minion base (`CleansingMonsterBase.ot`) adds `set_is_cleansing_fire_influenced = true` and the shared
spawn/death visuals — full text in §12.

---

## 9. Sockets, bone groups, skin

`ClientAnimationController` (verbatim):

```
	skeleton = "Art/Models/MONSTERS/TheCleansingFireBoss/rig.ast"
	socket = "aux_light_attach"
		parent = "head_jntBnd"
		translation = "0 -55.1245 18.6912"
	socket = "aux_melee"
		parent = "root_jntBnd"
		translation = "0 0 -260.489"
	socket = "aux_melee_01"
		parent = "hip_jntBnd"
		translation = "0 0 -10"
	socket = "aux_target_head_01"
		parent = "head_jntBnd"
		translation = "0 0 -6.9502"
	socket = "aux_target_head_02"
		parent = "head_jntBnd"
		translation = "0 -13.2526 -3.0036"
	linear_allowed_contraction = 0.600
	bend_allowed_angle = 0.800
	tangent_viscosity_multiplier = 0.100
	animation_velocity_factor = 10.000
	animation_force_factor = 100.000
```

`SkinMesh { skin = "Art/Models/MONSTERS/TheCleansingFireBoss/TheCleansingFireBoss.sm" }`.

**`aux_light_attach` is 55.12 units *below* the head bone** (`translation "0 -55.1245 18.6912"`) — the boss
light is not a headlamp, it hangs at chest height. `aux_melee` sits 260.5 units in front of `root_jntBnd`,
matching the 240-unit melee rectangle reach in §6.

`BoneGroups` (33 groups, verbatim in [`exarch-ao.json`](../data/exarch-ao.json)) — the ones any future
implementation needs:

| group | bones |
|---|---|
| `melee` | `aux_melee root_jntBnd` |
| `grp_melee_01` | `hip_jntBnd aux_melee_01` |
| `frameupper` | `R_cape_jntBnd_1 R_clavicle_jntBnd head_jntBnd L_clavicle_jntBnd L_cape_jntBnd_1` |
| `grp_cyl` | `root_jntBnd R_shoulder_jntBnd` |
| `grp_R_Arm` / `grp_L_Arm` | `*_elbow_jntBnd + 3 twist bones + *_wrist_jntBnd` |
| `grp_R_Arm_01` / `grp_L_Arm_01` | the `*_b_*` second-arm twins |
| `grp_head`, `grp_neck`, `grp_chest`, `grp_belly`, `grp_waist`, `root`, `parent_attach_group` | body chain |
| 8 × `grp_{L,R}_{shoulder,elbow,wrist,hand}_{01,02}_01` | per-arm IK-ish spans |

The rig has **two independent arm chains** (`L_/R_` and `L_*_b_/R_*_b_`), which is why four trails fire on
`dash_01` (one per hand) and why the barrage alternates two muzzles (§5.1). Note `bone_group = "grp_L_shoulder_01_01 false L_shoulder_jntBnd L_clavicle_jntBnd"` — the `false` is the third token of every group
line (it appears on all 33), it is not a bone name.

Animation-rate / scale: the only rate knobs in the boss `.ao` are the six `ClientAnimationController` physics
values above. **No per-clip `scale`, `animation_rate` or `speed` field exists in this `.ao`** (substring search
for `scale`, `rate`, `speed`, `duration`, `loop`: 0 hits outside the physics block). Per-clip speed is a
server-side action property, not an `.ao` one.

---

## 10. `epk` effect packs

All `.epk` are `RenderPasses { "passes": [ … ] }` JSON pointing at a `_passN.mat`.

| `.epk` | passes | attached objects / particles |
|---|---|---|
| `boss_death.epk` | 1 (`is_main: true`) → `boss_death_epk_pass0.mat` | — |
| `emissive_off.epk` | 1 (main) → `emissive_off_epk_pass0.mat` |  |
| `rune_turn_on.epk` / `rune_turn_off.epk` | 1 (main) each |  |
| `spawn_in.epk` | 1 (main) |  |
| `snake_debuff.epk` | 1 (`is_main: false`) → `snake_debuff_epk_pass1.mat` | `AttachedObject "<root>" "…/ao/SnakeDebuffAudio.ao"` |
| **`snake_debuff_player.epk`** | 1 (non-main) → `snake_debuff_player_epk_pass1.mat` | `ParticleEffect "full_L_leg" …/pet/debuff_frameupper.pet`, `ParticleEffect "full_R_leg" …/pet/debuff_frameupper.pet`, `ParticleEffect "grp_head" …/pet/debuff_head.pet`, `AttachedObject "<root>" …/ao/SnakeDebuffAudio.ao` |

**`snake_debuff_player.epk` is the player-side debuff**: it names **player** bones (`full_L_leg`, `full_R_leg`,
`grp_head`), not boss bones. That is the "Cleansing Fire / searing" mark the encounter puts on the player — an
upper-body/leg particle frame plus the head flame. It is `read-in-build` that the bones are player bones
(the names `full_L_leg` / `full_R_leg` / `grp_head` are the standard player skeleton groups).

---

## 11. Which slot truly serves which skill — the complete read-in-build chain

The server sends an **action name**; the client picks the `.act` slot. The chain is

```
ActiveSkills.ActionType → ActionTypes.Id          (the action the server names)
GrantedEffects.ActiveSkill → ActiveSkills._row    (the effect row)
GrantedEffects.Animation  → Animation._row → Animation.Id   ← that Id IS the .act slot name
GrantedEffects.CastTime                            = clip length in ms
```

Both `ActiveSkill` and `Animation` on `GrantedEffects` are **row indices**, not string ids (this is the
direction the RE-database skill documents: `GrantedEffects.ActiveSkill` and `.Animation` are row numbers into
`ActiveSkills` and `Animation`). Reading them through `Animation.Id` gives the slot name **verbatim**, so most of
what follows is *read*, not inferred.

All rows below read out of `data/client.db` on 2026-12-04 (`GrantedEffects` where `Id like '%Cleansing%'`, 32 rows).

### 11.1 The boss's own effect rows

| `GrantedEffects._row` | `Id` | `CastTime` (ms) | `Animation` row → `Animation.Id` (= `.act` slot) | `ActiveSkills` → `ActionTypes` | binds to clip | grade |
|---|---|---|---|---|---|---|
| **8250** | **`EASCleansingBossBugBarrage`** | **4000** | 24 → **`SpellProjectileFire`** | 1130 `empty_action_spell` → 732 **`EmptyActionSpell`** (18594) | `bug_barrage_01` | **read** |
| **8251** | **`EASCleansingBossMurderLantern`** | **6000** | 32 → **`SpellAreaOfEffectFire`** | 1130 `empty_action_spell` → 732 `EmptyActionSpell` | `lantern_01` | **read** |
| **12182** | **`SummonMovingFlameWall`** | **2500** | 28 → **`SpellProjectileUpwardFire`** | 1789 `summon_moving_flame_wall` → 1149 **`SummonMovingFlameWall`** (8899) | `summon_flame_wall_01` | **read** |
| **12183** | **`PushMovingFlameWall`** | **2000** | 29 → **`SpellProjectileUpwardCold`** | 1790 `push_moving_flame_wall` → 1150 **`PushMovingFlameWall`** (57221) | `push_flame_wall_01` | **read** |
| **10553** | **`DTTCleansingBossDashSlash`** | **1333** | 86 → **`DodgeForward`** | 1477 `dash_to_target` → 975 **`DashToTarget`** (9978) | `dash_01` | **read** |
| 4563 | `MMSCleansingBossBugBarrage` | 1000 | — (none) | 536 `monster_mortar` → 312 **`MonsterMortar`** (35572) | — (no animation) | read |
| 7372 | `GACleansingBossDashSlash` | 1000 | — | 1241 `geometry_attack` → 806 **`GeometryAttack`** (55741) | — | read |
| 7396 / 7397 | `GSCleansingBossLanternExplosion` / `…Uber` | 1000 | — | 1242 `geometry_spell` → 807 **`GeometrySpell`** (52470) | — | read |
| 12177 | `CleansingFireWall` | 2200 | — (none) | 1788 `cleansing_fire_wall` → 1148 **`CleansingFireWall`** (56418) | — (no animation) | read |
| 12178–12181 | `CleansingFireWall2` … `CleansingFireWall5` | 2200 each | — | same as 12177 | — | read |

**Four of the five conclusions I had marked "inferred" are in fact read**, and one of my "not-established"
findings resolves:

- `SpellProjectileUpwardCold` **does** serve `PushMovingFlameWall` (confirmed, not inferred).
- `bug_barrage_01` / `lantern_01` **are** bound by `GrantedEffects.Animation`, they simply have no
  `ActiveSkills.Id` containing "bug" or "lantern" — the action is the generic `EmptyActionSpell` (HASH16 18594),
  i.e. "play the slot, do nothing else". That is exactly why `CleansingBoss.ot` has **no** `on_start_<action>`
  handler for the barrage or the lantern while it *does* have one for `CleansingFireWall` and
  `SummonMovingFlameWall`. My earlier `ActiveSkills` search was against the wrong table.
- The canonical names are now known: the AoE cast is **"Murder Lantern"** (`EASCleansingBossMurderLantern`) and
  its detonation is a **separate geometry spell** `GSCleansingBossLanternExplosion` (+ an `…Uber` variant).
  So the two-stage read in §14.3 is correct and the two stages have different owners.

### 11.2 `CleansingFireWall` has no animation slot — and that is the mechanism

`GrantedEffects 12177 CleansingFireWall` (`CastTime 2200`) has **`Animation = NULL`**. Five variants
(`CleansingFireWall` … `CleansingFireWall5`), all `CastTime 2200`, all the same `ActionType`.
So the wall action plays **no boss clip at all**: `CleansingBoss.ot` instead does
`AddAttachedObjectToBones( '…/on_act_teleport_idle.ao', root_jntBnd, 2 )` on `on_start_CleansingFireWall`
(and detaches it on `on_end_or_destroy_…`), i.e. the boss stands still with the teleport-streamer rig on its
root for the 2.2 s while **five wall entities** (the `…2` … `…5` variants, `CastTime` 2200 each) do the actual
work. That is consistent with the `.act` having no `CleansingFireWall` slot and with `ao/flame_wall.ao`
(`start`/`loop`, `loop → loop_moving`) being a free-standing object.

### 11.3 Minion effect rows (same chain)

| row | `Id` | `Animation` → slot | action |
|---|---|---|---|
| 4561 | `MMSAtlasInvadersCleansingFodder1` | 20 → `SpellProjectile` | 312 `MonsterMortar` — fodder1's mortar (`flying_throw_mortar_01`) |
| 7378 / 7384 / 7385 | `GAAtlasInvadersCleansingFodder2Slam` / `…SlamBig` / `…SlamBigUber` | — | 806 `GeometryAttack` |
| 12188 | `GSCleansingPhantasmExplode` | 22 → `SpellAreaOfEffect` | 807 `GeometrySpell` |
| 12189 | `GSCleansingPhantasmPossessedNova` | — | 807 `GeometrySpell` |
| 12190 | `GTCleansingPhantasmPossessedNova` | 22 → `SpellAreaOfEffect` | 959 `GeometryTrigger` (10221) |

Note `cleansingfodder2.act` has **no `SpellProjectile` slot**, so `MMSAtlasInvadersCleansingFodder1`'s slot is
the fodder1 (harpy) mortar and `fodder2`'s slam is pure geometry (no animation slot) — its visual comes from the
`.epk` swaps in `cleansingfodder2.ot`, §12.2.

### 11.4 The slot list is exactly 15, and the element tags are odd

The Exarch's `.act` uses only **Fire**-tagged spell slots plus **one Cold** slot. There is **no**
`SpellAreaOfEffectLightning`, no `SpellAreaOfEffectCold`, no `SpellProjectile`, no `GroundSlam`, no `Cyclone`,
no `BlastRain`, no `LongOpen`, no `ChangeToStance3`. A server skill sent with any of those slot names will fall
back to whatever the client does with a missing slot. And note the two flame-wall slots are
`SpellProjectileUpward**Fire**` / `SpellProjectileUpward**Cold**` — the element tags are decorative here; both
are `ProjectileUpward` and the pair is distinguished by `_Fire`/`_Cold`, not by damage type.

### 11.5 Clip lengths (from `CastTime`), and the ones still unknown

| clip | length | source |
|---|---|---|
| `bug_barrage_01` | **4000 ms** | `GrantedEffects 8250 CastTime` |
| `lantern_01` | **6000 ms** | `GrantedEffects 8251 CastTime` |
| `summon_flame_wall_01` | **2500 ms** | `GrantedEffects 12182 CastTime` |
| `push_flame_wall_01` | **2000 ms** | `GrantedEffects 12183 CastTime` |
| `dash_01` | **1333 ms** | `GrantedEffects 10553 CastTime` |
| `teleport_start_01` | **2000 ms** | `monster_stance_clips` row 9025 |
| `CleansingFireWall` (the boss's own hold) | **2200 ms** | `GrantedEffects 12177 CastTime` |

`monster_stances` **row 47** is this boss's stance entry (read-in-build):
```
{'_row': 47,
 'act': 'Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss.act',
 'amd': 'Art/Models/MONSTERS/TheCleansingFireBoss/rig.amd',
 'ao' : 'Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss.ao'}
```
and `monster_stance_clips` holds **only three** rows against it — the pool the server needs a `contact` + a
`length` for:

| `_row` | `pool` | `animation` | `contact` (ms) | `length` (ms) |
|---|---|---|---|---|
| 9025 | `ChargeStart` | `teleport_start_01` | **917** | 2000 |
| 9026 | `SpellAreaOfEffectFire` | `lantern_01` | **5112** | 6000 |
| 9027 | `SpellProjectileFire` | `bug_barrage_01` | **1500** | 4000 |

Those `contact` values are identical to the `.ao` marker times (0.9167 / 5.1125 / 1.5000 s), which is a clean
two-source cross-check on my §5 table.

**Still unknown: the length of the 10 clips the server never times** — `idle_01`, `run_01`, `flinch_small_01`,
`death_01`, `emerge_01`, `idle_intro_01`, `teleport_01`, `teleport_end_01`, `lantern_start_01`,
`lantern_end_01`, `attack_01`, `attack_02`. No client table carries them (they are not in a
`granted-effect/action` pool) and `rig.amd` is not text.

### 11.6 The boss's row identity (read-in-build)

`MonsterVarieties` row **9588**:

```
Id                    = Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss
Name                  = The Searing Exarch
Stance                = stance2
BaseMonsterTypeIndex  = Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss
ACTFiles              = ["…/CleansingBoss.act"]
AOFiles               = ["…/CleansingBoss.ao"]
```

So **`Stance = stance2` is a literal field value**, not an inference from `create_stance2` — the boss is
*placed* in `stance2` at spawn. §3 stands, now with a table citation.

> Sibling note [`C-clips-and-timing.md`](C-clips-and-timing.md) derives the same chain from the clip tables
> (§27 of that note lists `GrantedEffects` rows 8250/8251/12182/12183 and the same `Animation` slots). The two
> notes agree; I have not touched it.

---

## 12. The minions

### 12.1 `.act` files (all 6, verbatim in `data/exarch-act.json`)

`cleansingfodder1.act` (800 B) — model `Art/Models/MONSTERS/HarpyMonster/rig.amd`, `movement_speed 500`:

```
animated_object "Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingFodder1.ao"
{
	Idle = "flying_idle_01";
	Run = "flying_run_01";
	TakeHit = "flying_flinch_bwd_01";
	Death = "flying_death_bwd_01";
	Melee = "flying_attack_01";
		then "flying_attack_02";
	SpellProjectile = "flying_throw_mortar_01";
	Emerge = "flying_emerge_01";
}
movement_speed 500
action_set monster
```

`cleansingfodder2.act` (834 B) — model `VaalMonsters/VaalCultistBeast/rig.amd`, **two stances with different
movement speeds** (the only minion with a `movement_speed` inside a stance block):

```
animated_object "Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingFodder2.ao"
{
	movement_speed 200
	
	Idle = "idle_01";
	Run = "run_01";
	TakeHit = "flinch_01";
	Death = "death_01";
	Melee = "attack_01";
		then "attack_02";
	ChangeToStance2 = "rage_01";

	stance stance2
	{
		movement_speed 800
		Run = "chain_run_01";
		Melee = "rage_attack_01";
	}
}

action_set monster
```

`cleansingfodder3.act` (556 B) — `MaggotHusk/MaggotHusk/rig.amd`, `movement_speed 100`
(`Idle "idle_01"`, `Run "walk_01"`, `TakeHit "flinch_small_01"`, `Death "death_01"`, `Melee "attack_01"` → `then "attack_02"`).

`cleansingfodder4.act` (644 B) — `movement_speed 350`, **the only `.act` that lists several clips comma-joined**
for death, and a 4-hit melee chain:

```
	Idle = "idle";
	Run = "run2";
	TakeHit = "flinch";
	Death = "death,death1,death2,death3,death4";
	Melee = "attack1";
		then "attack2";
		then "attack3";
		then "attack4";
```

`cleansingphantasm.act` (532 B) — `movement_speed 350`, `Emerge = "possess_01"` (the phantasm's emerge *is*
its possess animation).

### 12.2 Minion mechanism worth copying

- **`CleansingMonsterBase.ot`** (1 712 B, `abstract`) — every fodder inherits the same spawn / death visuals:

```
BaseEvents { set_is_cleansing_fire_influenced = true }

client {
	StateMachine {
		on_state_visible_0 = { DisableRendering(); }
		on_state_visible_1 = {
			EnableRendering();
			PlayEffect( '…/CleansingFire/ao/spawn.ao' );
			AddEffectPack( CleansingFireSpawnInEPK );
		}
		create_state_visible_0 = { DisableRendering(); }
		create_state_visible_1 = { EnableRendering(); }
	}
	Life {
		on_death = { AddEffectPack( '…/AtlasofWorldsBosses/Doom_Minions/EPK/monster_death_emissive_off.epk' ); }
		on_spawned_dead = { AddEffectPack( '…/CleansingFire/epk/emissive_off.epk' ); }
	}
}
```

  Note the **cross-boss borrow**: the death emissive-off pack is `AtlasofWorldsBosses/Doom_Minions/EPK/…`, not a
  CleansingFire asset. (Symmetrically, the Eater's `ConsumeBoss.ot` borrows
  `AtlasofWorldsBosses/CleansingFire/epk/boss_death.epk` for its own death.)
- **Fodder2's rage phase** (`cleansingfodder2.ot`, 3 330 B) is entirely `.epk` swaps on `ChangeToStance2`:
  `RemoveEffectPack(…/EPK/fodder2_enraged_off.epk); AddEffectPack(…/EPK/fodder2_enraged_idle.epk)` and the exact
  reverse on `on_event_slam_for_rage_attack_01`, which also creates a **decal** via a local variable:
  `local slam_decal = PlayEffect( '…/ao/fodder2_slam_decal.ao', default, 1, 1, 0, inherit, 0, 0, 0, ContactPosition ); slam_decal.AddEffectPack( '…/EPK/fodder2_slam_decal.epk' );`
- **`cleansingphantasm.ot`** reuses the Archnemesis kit wholesale:
  `PlayEffect( 'Metadata/Effects/Spells/monsters_effects/League_Archnemesis/Phantasm/teleport.ao' )`,
  `…/Phantasm/build_up.ao`, `…/Phantasm/poccess_impact.ao` (sic, shipped typo), `…/Phantasm/epk/pocession_on.epk`,
  plus `Delay( 0.7, … )` / `Delay( 0.9, … )` on the possession target. It also sets
  `SetGlobalAnimationSpeed( 0.4 )` while possessing and is otherwise fully non-interactive
  (`base_cannot_be_damaged = 1`, `cant_touch_this = 1`, `set_monster_no_drops_or_experience = 1`).

### 12.3 Minion `.ao` highlights (read-in-build)

| file | controller model | notable |
|---|---|---|
| `cleansingfodder1.ao` | `MONSTERS/HarpyMonster/rig.amd` | markers `flying_spellcast_01` contact **0.984**; `flying_throw_mortar_01` contact **0.585**; 30 sound clips incl. `guarding_flying_*`, `swoop_01`; `DecalEvents` on both deaths; particles `melee_attack_02/01.pet` |
| `cleansingfodder2.ao` | `VaalMonsters/VaalCultistBeast/rig.amd` | `view_of "run_01" → "run_01_noblendin"`; `rage_01` has **2 × `slam`** + 2 `ScreenShake`s and `InterruptSkill` on `rage_attack_01` at 2.267; sounds `RageScream, RageFire ×2, SlamRage ×2`; trails `fodder2_arms.trl ×2` |
| `cleansingfodder3.ao` | `MaggotHusk/MaggotHusk/rig.amd` | one marker only: `death_01` `blaze` at **0.285** + a decal — this is the burning corpse |
| `cleansingfodder4.ao` | `extends "Metadata/Parent"` + `BaseAnimationEvents` (no `metadata` line — the rig path is not in text) | 27 sound clips with the shipped randomisation syntax `Gore_Impact_LNG_$(#).ogg%50`, `Fall_$(#).ogg`, `Dirt_$(#).ogg`; `Melee` has 4 clips `attack1..4`; particles `fodder4_melee_01..05.pet` (`attack3` fires **two**: `_04` + `_03`); `DecalEvents` on all 5 deaths at 0.250 and on `flinch` at 0.020; `spellcast_projectile` plays `arms.pet ×2` |
| `cleansingphantasm.ao` | `Art/Models/MONSTERS/MinionOnKill/rig.amd`, **`view_of "teleport_01" → view_name "possess_01"`** (the only `view_of` in the whole Exarch set) | the possess clip is literally a *view* of a `teleport_01` clip — the phantasm's emerge/possess is the generic teleport animation renamed |

---

## 13. Effect-tree census — the directory names themselves

Both families sit under
`metadata/effects/spells/monsters_effects/atlasofworldsbosses/`, and **only two** directories in that whole
5 123-path tree contain `cleansing`:

| directory | total | `.pet` | `.ao` | `.trl` | `.epk` | `.mat` | `.fxgraph` |
|---|---|---|---|---|---|---|---|
| **`cleansingfire/`** | **124** | 56 | 35 | 10 | 7 | 8 | 8 |
| **`cleansingfodder_minions/`** | **54** | 27 | 9 | 3 | 6 | 4 | 5 |

(By the Eater's convention the counts differ slightly: the Eater table counted `.mat` inside `.epk`. Here the
two are separated and both are given, so 35 `.ao` + 1 is the `action_frame_ao_pass0.mat`-style artefact —
`cleansingfire/ao/` holds 35 `.ao` **plus** `action_frame_ao_pass0.mat`, i.e. 36 files.)

`cleansingfire/` breaks down as: `ao/` 36 · `pet/` 66 · `epk/` 14 · `graph/` 8.
`cleansingfodder_minions/` breaks down as: `pet/` 30 · `epk/` 10 · `ao/` 9 · `graphs/` 5.

For scale, the sibling directories in the same parent (the whole Atlas-invader boss set):

| dir | files | | dir | files |
|---|---|---|---|---|
| `memories_zana` | 2 836 | | `elderguardian` | 116 |
| `maven` | 500 | | `swampbehemoth` | 99 |
| `theblackstar` | 194 | | `crimsonpriest` | 90 |
| **`thetangle` (Eater)** | **152** | | `atziri` | 83 |
| `doompersonified` | 145 | | `elder` | 81 |
| **`cleansingfire` (Exarch)** | **124** | | `theshaper` | 64 |
| `cleansingfodder_minions` | 54 | | `vilainther` | 62 |
| `tangled_minions` | 42 | | `touching_tentacle_orb` | 25 |
| `doom_minions` | 20 | | `blackstar_minions` | 37 |

The Exarch is the **second-largest** self-contained boss effect family after the Eater, and he has **no**
third directory (the Eater had `tangled_minions/` + `touching_tentacle_orb/`; the Exarch's minions share
`cleansingfodder_minions/` and reuse `league_hellscape`, `league_archnemesis` and `doom_minions` assets).

---

## 14. The signature visuals, named from the assets

Each row names the attack, what it looks like, and the asset paths that are the evidence. Times and paths are
read-in-build; the "looks like" sentence is my description of what those assets are.

### 14.1 Scythe melee combo — `Melee` → `attack_01` → `attack_02`

A two-clip scythe combo: a 338° cone sweep, then a mirrored pair of 180 × 240 slabs.
Evidence: `cleansingboss.ao` `Melee` section (§6); particles `pet/melee_attack_01.pet`,
`pet/melee_attack_02.pet`, `pet/melee_attack_02_01.pet`; sound `Foley/ScytheSwish1`, `ScytheSwish2A`,
`ScytheSwish2B`; trail arm groups `grp_L_Arm/grp_R_Arm`.
**No slide/lunge** — `ChargeStart`/`ChargeEnd` are the teleport, not the melee.

### 14.2 The projectile barrage — `SpellProjectileFire` → `bug_barrage_01`

Called "bugs" in the assets. 42 alternating muzzle flashes over 2.05 s at 20.5/s, marching forward 12–14 units
(§5.1), each projectile a separate numbered rig:
`CleansingFire/ao/bug_proj_01.ao … bug_proj_10.ao` (10 variants, each `contact` at 0.750–0.755 s,
`TrailsEffect[bug_projectile.trl]`, sound `BugStart.once.ogg, BugLoop`), impacting with
`ao/bug_impact.ao` (`pet/bug_impact.pet`, `pet/bug_impact_cyl.pet`) — the `_cyl` variant is the cylinder-shaped
impact for a barrage that has already spread.
Cast FX: `ao/on_act_bug_barrage.ao` → `pet/on_act_start.pet`, `pet/orb_01.pet`, `pet/on_act_shockwave.pet`,
10 × `pet/on_act_bug.trl`, sound `FX_MortarStart / FX_BugRune / FX_BugEnd` (§7.5.1 for the times).

**A separate, unowned hazard telegraph also lives in this family.** `cleansingfodder_minions/ao/meteor_fall.ao`
contains `pet/meteor_marker.pet` — a `PointEmitter` on `Tex/shock_01.mat` whose `emit_scale` grows
**17.9805 → 55** over `max_emitter_duration 2.2` s (a ground marker expanding from 18 to 55 units in 2.2 s),
alongside `pet/meteor_cyl.pet`, `pet/meteor_shock.pet`, `pet/meteor_impact_PTEmit.pet` and `ScreenShake[1]` at
2.361. `cleansingfodder_minions/ao/meteor_improved_01.ao` is the same idea built on
`Art/particles/monster_particles/League_Hellscape/mechanics/MBs/hazards/meteor01.amd` — a **borrowed Hellscape
meteor**, `contact` at 1.821 s with `hazard_meteor_small_marker/core/aoe.pet`.
**Caveat:** `meteor` appears in **0 of the 17 extracted `.ot` and 0 of the 6 `.act`**, so no entity in this
family is proven to play them; `not-established` whether they belong to the Exarch's barrage, to a different
invader boss, or to the arena. They are listed here because they ship in *his* effect directory.

### 14.3 The "Murder Lantern" / ring-of-fire AoE — `SpellAreaOfEffectFire` → `lantern_01`

The canonical names are in the tables (read-in-build): the cast is
**`EASCleansingBossMurderLantern`** (`GrantedEffects` 8251, `CastTime 6000`) and the detonation is a
**separate geometry spell `GSCleansingBossLanternExplosion`** (`GrantedEffects` 7396) with an Uber twin
**`…LanternExplosionUber`** (7397) — the same effect at two difficulties, no extra animation row.

The cast is the slowest in the file: **6 000 ms** total with the single `contact` marker at **5.1125 s** and
cloth foley at 0.322 s and 4.765/4.825 s (arms held up the whole time).
Cast FX `ao/on_act_lantern.ao`: `pet/on_act_lantern_rune.pet`, `pet/on_act_lantern_emit.pet`,
`pet/lantern_sparks_emit.pet`, sound `FX_Arms, FX_MegaCharge`, particles run **2.841 s**.
Detonation FX `ao/lantern_explode.ao`: `pet/slam_crater_PTEmit.pet`, `pet/lantern_slam_01_cyl.pet`,
`pet/lantern_slam_cyl_01.pet`, **`ScreenShake[1]`**, sound `FX_MegaImpact`. The `_cyl` names say the blast
volume is a **cylinder**, and there are **two** of them (`lantern_slam_cyl_01` + `lantern_slam_01_cyl`) —
a two-radius blast (inner/outer) rather than a single sphere.
`lantern_explode.ao` is not referenced by `CleansingBoss.ot` or `.act` → the lantern itself is a separate
entity server-side; `not-established` which `.ot`.
Companion bookend clips (sound-only) `lantern_start_01` / `lantern_end_01` exist on the boss `.ao` (§4).

### 14.4 The moving flame wall — `CleansingFireWall` / `SummonMovingFlameWall` / `PushMovingFlameWall`

Three separate actions (all read-in-build, §11.1–11.2), and the boss only animates on two of them:

| action | `GrantedEffects` | `CastTime` | boss animation slot | boss clip |
|---|---|---|---|---|
| `CleansingFireWall` (+`…2`…`…5`, 5 variants) | 12177–12181 | 2200 each | **none** (`Animation = NULL`) | — (`on_act_teleport_idle.ao` attached to `root_jntBnd`) |
| `SummonMovingFlameWall` | 12182 | 2500 | `SpellProjectileUpwardFire` | `summon_flame_wall_01` |
| `PushMovingFlameWall` | 12183 | 2000 | `SpellProjectileUpwardCold` | `push_flame_wall_01` |

Two distinct rig effects:

- **summon** (`on_act_flamewall.ao`): nine `pet/flame_wall_fire.pet` emitters plus
  `pet/summon_flamewall_flash.pet`, a `flame_wall_on_act.trl` trail, sound `FX_FlameStart / FX_FlameStartEnd`.
  `flame_wall_fire.pet` is a `PointEmitter` on `Art/…/CleansingFire/Tex/faded_ring.mat` with mesh
  `template_models/normalized_prtcls/ring3.fmt`, `AlphaBlend`, `FaceCamera`, 10 pps, `particle_duration 0.3` —
  i.e. **a vertical curtain of camera-facing fire rings**, nine of them lit one after another (§7.5.1).
- **push** (`onact_push_flamewall.ao`): `pet/push_flamewall_charge.pet`, `pet/shockwave.pet`,
  `pet/wind_box.pet`, trail `push_on_act.trl`, sound `ThrowWall / WallStart / WallImpact`.
  The `wind_box` + `shockwave` pair is the **shove** that sends the wall forward.
- The wall itself as an entity: `ao/flame_wall.ao` with `start` and `loop` clips and the `loop → loop_moving`
  view. `pet/flame_wall_start.pet` + `pet/flame_wall_box.pet`, sound `Start.once.ogg` and `FireLoopMove`.
- Placement: `.ot` `Actor.on_effect_event_end_face_for_SummonMovingFlameWall` puts it
  `GetLocation() + RotateLocation( [0, -25] )` — **25 units in front**.

### 14.5 The blink / teleport — `ChargeStart` / `Charge` / `ChargeEnd`

Three clips: `teleport_start_01` (`contact` 0.9167) → `teleport_01` (no markers, only `VO_Breath` 0.461) →
`teleport_end_01` (`contact` 0.0000). The streamer rig `ao/on_act_teleport_idle.ao` has clips
`idle` (`teleport_idle.pet`, `plasma_teleport.pet` ×2) and `start` (`teleport_start.pet`); `Charge` uses `idle`
as `subanim_continue`, `ChargeEnd` uses `end` as a `subanim` — **but the file defines no `end` clip's
particles**, so the `end` clip is a bone-only animation. The separate standalone `ao/teleport.ao` (ash poof,
`pet/poof_ash.pet`, sound `Teleport`) is the *other* teleport flavour and is used by the phantasm, not the boss.
`dash_01` is the non-teleport movement: `leave_ground` 0.3333 / `contact` 0.5065 / `hit_ground` 0.8333 with
four blade trails from 0.343 s.

### 14.6 The death — two-stage

`death_01` markers `actionframe` **3.5363** → `adddeathepk` **4.0023**.
Stage 1: `PlayEffect( '…/ao/action_frame.ao' )` — a `FmtParent` render-pass mesh.
Stage 2: `AddEffectPack( '…/epk/boss_death.epk' )` — the `boss_death_epk_pass0.mat` pass.
Concurrently `ao/on_act_death.ao` runs `pet/death_grd_emit.pet`, `pet/on_act_death_suck.pet`,
`pet/on_act_death_rune_slam.pet`, `pet/on_act_death_shock.pet`, `pet/death_box_emit.pet` over **3.833 s** with
sound `FX_DeathCharge / FX_DeathImpact`, and the robe plays its own `death_01`. `pet/death_orb.pet` is present in
the folder but is **not** referenced by `on_act_death.ao`.
Voice: `VO_DeathScream` at **2.977 s** on `L_wrist_jntBnd` (sic — the bone a 3-second-in scream is bound to).

### 14.7 The cleansing-fire residue / player debuff

Two things carry it, and both are assets:

1. **The arena's ambient ash, applied to the player**: `metadata/environmentsettings/endgameprimordialboss3.env`
   has, verbatim, `"area": { "ground_scale": 0.004, "player_environment_ao":
   "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/CleansingFire/ao/env_ash_embers.ao" }` — i.e. the
   area itself mounts `env_ash_embers.ao` (`pet/env_ash_embers.pet`, skeleton `…/MBs/env/MBs/envbox.amd`) onto
   the **player**, so the ash drift follows the camera, not the ground.
2. **The debuff mark on the player's body**: `epk/snake_debuff_player.epk` (see §10) attaches
   `pet/debuff_frameupper.pet` to `full_L_leg` and `full_R_leg` and `pet/debuff_head.pet` to `grp_head`, with
   `ao/SnakeDebuffAudio.ao` looping `SnakeDebuff.loop.ogg`. The ground rune that broadcasts it is `ao/snake_rune.ao`
   (`idle_on` = `snake_rune_PTEmit.pet` + `LoopRune`; `on` = `snake_rune_fire.pet` + `StartTone, StartRune` at
   0.504; `off` = `EndRune`), with `graph/snake_rune.fxgraph` and `epk/snake_debuff.epk` for the caster side.

### 14.8 The arena rune

`metadata/monsters/atlasinvaders/cleansingmonsters/cleansingfirearenarune.ot` (1 508 B) — a `server_only`
object (`Positioned { object_size = 0 blocking = false force_placement = true }`) whose `Animated` block is

```
	animated_object = "…/CleansingFire/ao/arena_glow.ao"
	on_end_start = { PlayAnimation( idle ); }
	on_end_end = { PauseAnimation(); }
```

driven by `StateMachine { define_shared_state = "active;"
on_state_active_1 = { PlayAnimation( start ); } on_state_active_0 = { PlayAnimation( end ); } }`.
`arena_glow.ao`'s only content is `SoundEventType FX_GlowStart` plus skeleton
`…/CleansingFire/MBs/center_rune/rig.amd` — the glow is a **skinned .amd animation**, so the rune's visual
lives outside the GGPK's text. `pet/idle_arena.pet` and `graph/ground.fxgraph` are the matching assets.

---

## 15. The arena

`metadata/terrain/endgame/mapatlasprimordial/primordialboss3/` (all extracted, `.dgr`/`.arm`/`.tsi` are UTF-16 text):

```
graphs/primordial_boss_3.dgr   rooms/arena.arm   tiles/cleansingflame_arena.tdt
master.tsi                     tiles.tst         tiles/cleansingflame_fill.tdt
materials.mtd                  generate.rs       random_fill_tiles.gft
minimap/metadata_terrain_endgame_mapatlasprimordial_primordialboss3_tiles.{dds,mtp}
metadata/environmentsettings/endgameprimordialboss3{,_lantern}.env
```

`primordial_boss_3.dgr` verbatim: `version 20` / `Size: 4 4` / `Nodes: 1` / `Edges: 0` /
`3 4 0 "arena" I 1 "default" 100 0 N` → a **single 4×4-tile room**, one node, no branches.

`arena.arm` verbatim header: `version 31` / `3` / `black_inside_wall.gt` / `wildcard.et` /
**`"cleansing_flame_arena"`** / `5 1` / `4 4` / `"arena"` / `1 0`, then the marker list starts
`1` / `137 137 0 "mapboss"` / `0 0 0` / `1` / `137 36 3.14159 "default"` — one `mapboss` marker at tile
coords `137 137`, and a `default` spawn at `137 36` rotated `3.14159` rad. So the boss arena is
**one square tile plate with a boss marker in the middle**; there is no geometry that supports a
"rotating pizza" pattern (the Eater's `pizza_spin` needs a circular stage; the Exarch has none, and his
`.act` has no spin clip — consistent, §3).

`master.tsi` verbatim: `StoreyHeight 16` / `RoomUnitSize 5` / `OuterBufferSize 5 15 15 5` /
`OuterGroundType "Metadata/Terrain/black_inside_wall.gt"`.

### 15.1 The two `env` variants = a lighting phase

`endgameprimordialboss3.env` and `endgameprimordialboss3_lantern.env` are both JSON and differ only in lighting:

| key | base | `_lantern` |
|---|---|---|
| `directional_light.colour` | `[0.43974, 0.16157, 0.05857]` | `[0.43974, 0.21141, 0.05857]` (greener/warmer) |
| `directional_light.multiplier` | 1.54798 | **1.04298** (dimmer) |
| `player_light.intensity` | 0.5 | 0.4 |
| `environment_mapping.diffuse_cube` | `Art/2DArt/Cubemaps/TomocoOrange_diffuse.dds` | **`Art/2DArt/Cubemaps/Hellscape_diffuse.dds`** |
| `environment_mapping.specular_cube` | `…/TomocoOrange_specular.dds` | **`…/Hellscape_specular.dds`** |
| `environment_mapping.env_brightness` | 0.085 | **0.0** |
| `global_illumination.ambient_occlusion_power` | 1.5 | **4.34497** |
| `global_illumination.indirect_light_area` | 1.5 | 2.82399 |
| `global_illumination.thickness_angle` | 6.04898 | 20.0 |
| `camera.far_plane` | 4330.12109 | 3235.40307 |
| (only in `_lantern`) | — | `environment_mapping.vert_angle` |

So the "lantern" state **swaps the cubemap to the Hellscape set and kills env brightness** — a distinct,
darker, Hellscape-lit phase of the same arena. `not-established` what triggers the swap (no `.ot` or `.dgr`
line names the variant; area-level assignment is server data).

Both `.env` files carry the same audio: `"music": "CleansingFire"`, `"env_event_name":
"/Environment/CleansingFireArena.env"`, `"ambient_sound": "Audio/Sound Effects/Ambient/ScarsOfTheAtlas/CleansingFireArena.ogg"`,
`"ambient_bank": "Ambient/Trunk/EndGame/CleansingFireArena"`.

---

## 16. Read vs inferred — the summary table

| claim | grade |
|---|---|
| `CleansingBoss.act` text, all 15 slots, `movement_speed 400` | **read-in-build** (`cleansingboss.act`, quoted §2) |
| the two `stance` blocks and that `stance2` has only `Idle` + `ChangeToStance1` | **read-in-build** |
| the boss spawns in `stance2` | **read-in-build** — `MonsterVarieties` 9588 `Stance = "stance2"`, plus `create_stance2` in the `.ot` |
| every marker time (0.3333, 0.9167, 1.4228, 3.5661, 5.1125, …) | **read-in-build**; 3 of them cross-checked against `monster_stance_clips.contact` (917 / 5112 / 1500 ms) |
| `melee_data` (Cone 219.65 / 23.12 / 2.9496 rad; 2 × Rectangle 180 × 240 at ±0.3316 rad) and key-frame windows | **read-in-build** |
| the 42-marker `contact` sweep at 20.5/s, alternating two clusters | **read-in-build** (arithmetic on read values) |
| `boss_light.ao` contains no particle/light section | **read-in-build** (absence checked) |
| `CleansingBoss.ot` handlers, `Functions`, `Preload`, `GlobalAudioParamEvents` | **read-in-build** (quoted §8) |
| all 5 boss slot↔action bindings (`EASCleansingBossBugBarrage`→`SpellProjectileFire`, `EASCleansingBossMurderLantern`→`SpellAreaOfEffectFire`, `SummonMovingFlameWall`→`SpellProjectileUpwardFire`, `PushMovingFlameWall`→`SpellProjectileUpwardCold`, `DTTCleansingBossDashSlash`→`DodgeForward`) | **read-in-build** — `GrantedEffects.Animation` → `Animation.Id` (§11.1) |
| `CleansingFireWall` plays **no** boss animation (`Animation = NULL`, 5 variants, `CastTime 2200`) | **read-in-build** (§11.2) |
| clip lengths for `bug_barrage_01` / `lantern_01` / `summon_flame_wall_01` / `push_flame_wall_01` / `dash_01` / `teleport_start_01` | **read-in-build** — `GrantedEffects.CastTime`, `monster_stance_clips.length` (§11.5) |
| clip lengths for `idle_01`, `run_01`, `attack_01/02`, `death_01`, `emerge_01`, `idle_intro_01`, `teleport_01`, `teleport_end_01`, `lantern_start_01`, `lantern_end_01` | **not-established** — no client table times them and `rig.amd` is not text |
| the meaning of the numeric `2` in `AddAttachedObjectToBones(…, root_jntBnd, 2)` | **not-established** |
| which entity plays `lantern_explode.ao`, `meteor_fall.ao`, `meteor_improved_01.ao`, `flame_wall.ao` | **not-established** (0 references in the 17 extracted `.ot` / 6 `.act`); their `GrantedEffects` owners (`GSCleansingBossLanternExplosion`, the `meteor_*`) exist but the *spawning entity* does not appear in this family |
| the visual look of each attack (rings/curtains/cylinders) | **inferred** from `.pet` emitter type, mesh, material and `_cyl` naming |
| what triggers the `_lantern` `.env` swap | **not-established** (area-level server assignment; no `.ot`/`.dgr` names it) |
| anything about loudness / which `.ogg` a random bark picks | **not-established** — FMOD banks are not in the GGPK and this machine has no `FMOD/` dir |

---

## 17. What I could not extract

1. **`Art/Models/MONSTERS/TheCleansingFireBoss/rig.amd`, `rig.ast`, `TheCleansingFireBoss.sm`** — the actual
   animation curves (loop flags, bone keyframes, and the length of the 10 clips no client table times, §11.5).
   Not text; not requested. The `.ao` gives event times only, and `GrantedEffects.CastTime` fills in 5 of them.
2. **FMOD sound banks.** The GGPK's only audio extension is `.ogg` (35 429 files, all under
   `audio/dialogue/`); every `SoundEventType` filename here is an FMOD *event path*. `F:\LxClient` has
   `D3D12`, `Redist`, `Streamline` but **no `FMOD/`**, so no boss sound can be checked.
3. **`boss_light.ao`'s light.** The file has `default_animation "light_idle_on"` and a skeleton and nothing else
   — no `Lights` block, no `ParticleEffects`. The four `light_*` clips are referenced by the `.ot` but have no
   content in text. Whether the light is an emissive material on the `.amd` mesh or a runtime light cannot be
   established from text.
4. **The caller of `lantern_explode.ao`, `flame_wall.ao`, `maven_orb*.ao`, `maven_zap.ao`, `cleansing_wave*.ao`,
   `bug_impact.ao`, `meteor_*`.** None is referenced from the boss's `.ot`/`.act` or from any minion `.ot`/`.act`
   in `cleansingmonsters/`. They are played by server-spawned entities whose `.ot` is not in this boss's monster
   directory (likely `Metadata/Monsters/AtlasInvaders/…` hazards or the area's own objects). A targeted search
   of the whole 1 245 702-path index for `maven_orb` / `lantern` `.ot` was **not** run — that is the next step
   if a caller is needed.
5. **`CleansingFireArenaRune.ot`'s `on_state_active_*` driver** — the rune's own `.ot` is `server_only` and
   nothing in the extracted set sets its state.
6. **`.ais`** — the task listed `CleansingBoss.ais`; the client archive contains **zero `.ais` files**
   (`^metadata/.*\.ais$` is empty; the AI behaviour is server-side). Nothing to extract.
7. **Deliberately not done (out of scope / other agent's file):** `MonsterVarieties` / `GrantedEffects` skill
   rows, damage numbers, stat sets, and the boss's `ActiveSkills` beyond the three flame-wall rows in §11.
