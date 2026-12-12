# Sirus in the client's code (Orion)

The data side is [Sirus, Awakener of Worlds](sirus.md): the arena, the forms, the kit, the clips, the storms. This page
is the code side: how the client turns one of his skills into an action class, the classes behind the five `Orion*`
action types, the rows that pick his art, and what each skill's class does on the client.

Addresses are the 3.29.3c release's (build 327984); code addresses hold for every allowed build, data addresses
(vtables, strings, constants) do not ([tooling](../re/tooling.md) §11). Client stat ids are the `Stats` row + 1
(client 6433 = row 6432 `skill_behaviour_variation`). Offsets are into the action object.

## The action-type registry

`0x141947300` is the only writer, `register(name, constructor, collector, slots)`. It hashes the name and stores the
`(constructor, collector)` pair under that hash.

- **The hash** starts at 0, multiplies by `0x01000193`, xors each byte in, and folds the high and low 16 bits
  together. It reproduces `ActionTypes.HASH16`: `OrionBeamSweep` 19042 (`0x4a62`), `OrionMeteor` 28504 (`0x6f58`),
  `OrionCorridorBlast` 40973 (`0xa00d`), `OrionCircleMazeBlast` 42185 (`0xa4c9`), `OrionBeamBomb` 13449 (`0x3489`).
  The same hash names animation events (`create_corridor` `0xa37a`, `beam_left` `0x41a4`, `beam_right` `0xdbed`,
  `finish` `0xd9cf`, `stop_beam` `0xa32e`, `blast` `0x8a6a`).
- **The map** is the sorted vector at `0x1447603e8` (the function-local static of `0x1419475a0`), 24-byte records
  `{u16 hash, u8 slot, u16 pad, u64 constructor, u64 collector}`; `0x14197bd40` is its find-or-insert.
- **The two slots.** The fourth argument is 0 = both slots, 1 = slot 0 only, 2 = slot 1 only. `0x1419473e0`
  (`create(hash, actor, skill, flag)`) asks the actor for its controller (vtable `+0x148`) and reads its state at
  `+0x14c`: state `0xe` or `9`, or `0x25` with `+0x150 == 9`, selects slot 1; anything else, or no controller, slot 0.
  It finds the `(hash, slot)` record (`0x14197bee0`) and calls its constructor with the actor, the skill and the flag.
- **The collector pass.** `0x1419474d0` calls slot 0's collector, then slot 1's unless it holds the same pair.

**Two registration passes.** `0x1400fed40` (the `[STARTUP] Registration` step) calls `0x14194c880`, `0x14124b4e0` and
`0x141e0a9d0` in that order. The first two are flat lists of calls to tiny registration stubs (1,131 and 1,025 calls,
stub blocks `0x14196e930`–`0x14197bd10` and `0x141264d30`–`0x141270d30`), all with `slots = 0`, so the second pass
overwrites the first for the 834 names they share. The first pass registers four `Orion*` names (not `OrionBeamBomb`)
with constructors that stop at the base class and collectors that are the shared `0x1419e6d50` alone; the second
registers all five with the classes below, so those are the ones a lookup returns.

## How a skill becomes an action

`0x141ef0050` (the action factory the S→C `0x1ab` path goes through) finds the skill instance by the 16-bit skill id
the server sends, checks that the skill is usable, and passes the u16 at skill instance `+0x42` (the action type's
`HASH16`, from `ActiveSkills` → `ActionTypes`) to `0x1419473e0` with flag 0. No effect name, clip or object path is
on the wire.

The preload goes the other way: `0x141ef0f00` (a skill instance added to an `ActiveSkillManager`) calls `0x1419474d0`,
which runs the collectors for every action type the added skills use.

## The five classes

| action type | `ActionTypes` | class ctor | class vtable | size | base ctor | base vtable | collector |
|---|---|---|---|---|---|---|---|
| `OrionBeamSweep` | 1034 | `0x14127ee70` | `0x14337c8e0` | 0x368 | `0x141d1ac90` | `0x143587090` | `0x141416f90` |
| `OrionMeteor` | 1035 | `0x14127ed30` | `0x14337c358` | 0x338 | `0x141d1f120` | `0x143588ae8` | `0x14141a240` |
| `OrionCorridorBlast` | 1036 | `0x14127ec00` | `0x14337add8` | 0x338 | `0x141d1de90` | `0x143588048` | `0x141419ce0` |
| `OrionCircleMazeBlast` | 1037 | `0x14127eab0` | `0x14337b8d8` | 0x3a0 | `0x141d1be60` | `0x1435875a0` | `0x141d1c130` |
| `OrionBeamBomb` | 1039 | `0x1412d0520` | `0x1433801b8` | 0x3e0 | — | `0x1435885c8` | `0x1414151c0` |

Each base ctor passes the `HASH16` to the shared action ctor `0x1419e9b10` (→ `0x1419e5460`, vtable `0x14323e928`),
installs its base vtable and `0x14323e408` at `+0xa8`; the class ctor runs the base and then installs the class
vtable (and `0x14323e408` again). Second tables: maze `+0x318` `0x14337c858`, `+0x320` `0x14337bdf8`; meteor
`+0x318` `0x14337b358`; beam bomb `+0x318` `0x14337dae0`, `+0x320` `0x143587af0` then `0x14337da80`. `OrionBeamBomb`
has no base ctor: its class ctor calls `0x1419e9b10` with `0x3489` itself and swaps `0x1435885c8` for `0x1433801b8`.

Every class ctor (and the first pass's `0x141985ce0`) begins the same way: when its flag is 0 it asks the actor for
stats `0x36c` (`is_remote_mine`, row 875), `0x14c` (`is_trap`, row 331) and `0x35a` (`is_totem`, row 857) in turn and,
on the first non-zero answer, builds a shared class instead (`0x1419e5860`, `0x1419e5900`, `0x1419e59b0`; vtables
`0x1434c2db8`, `0x1434b9af0`, `0x1434c2350`). Monster/Sirus actors return 0 for all three, so they allocate their own
size and build the `Orion*` class. The `0x1ab` path passes flag 0.

### The collectors' art rows

The collectors fill a resource list: `MiscAnimated` by `HASH32` (`0x141e52b30`, key lookup `0x14228bed0`),
`MiscObjects` by `ObjectHASH32` (`0x141e53330`), metadata paths (`0x141e53420`) and `GroundEffectTypes` rows
(`0x141e544a0`). All but BeamSweep's start with the shared `0x1419e6d50` (the actor's own effect components).

| collector | rows (`HASH32`) |
|---|---|
| BeamSweep | `MiscAnimated` 3619 `AtlasExileOrionNukeBeamImpact` `nuke_beam_blast.ao` (`0xb2637bb2`), 3679 `AtlasExileOrionPermanentGroundDamage` `damage_NukeBeam.ao` (`0xce94536b`), 3699 `OrionGlobalHitEffects` `Hit_FX.ao` (`0x1fbc41d`) |
| Meteor | `GroundEffectTypes` 17 `OrionMeteor`; `MiscAnimated` 3622 `AtlasExileOrionMeteorRain` `Meteor_Rain.ao` (`0x7f254406`), 3623 `AtlasExileOrionMeteorImpact` `impact_Large.ao` (`0xa56ea289`), 3714/3715 `AtlasExileOrionMeteorPermaDamage1/2` `damage_MeteorRain_01/02.ao`, 3699 |
| CorridorBlast | `MiscObjects` 352/353 `AtlasExileOrionBlocking1/2` (`OrionBlockingWall1/2`, `0x6ff62d8a` / `0x837d318`); `Metadata/Projectiles/AtlasOrionCorridorBlast`; `MiscAnimated` 3814 `AtlasExileOrionCorridorProjectileExplode` `maze_meteor_impact.ao` (`0xa2ce450a`), 3699 |
| CircleMazeBlast | `MiscAnimated` 3779/3780/3781 `AtlasExileOrionMazeMeteor1Ring/2Rings/3Rings` `meteor_100/150/200.ao`, 3690 `AtlasExileOrionMazeMeteor` `maze_meteor.ao` (`0x29d35ddc`), 3691 `...MazeMeteorImpact` `maze_meteor_impact.ao`, 3734 `...CircleMazeMeteorMarker` `maze_meteor_incoming.ao` (`0xa0b5ffea`), 3777 `...TeleportFrom` `warp_down.ao`, 3778 `...TeleportTo` `maze_warp.ao`, 3733 `...CircleMazeGateway` `ExitHere.ao`; `MiscObjects` 354/355 `AtlasExileOrionBlockingExplode1/2` |
| BeamBomb | `GroundEffectTypes` 17; object types `Metadata/Monsters/AtlasExiles/OrionArenaObjects/OrionBeamBombClone` and `.../OrionBeamBomb` by path; `MiscAnimated` 3774 `AtlasExileOrionBeamBombExplosion` `maze_meteor_impact.ao` (`0xd12f4149`), 3699 |

`GroundEffectTypes` 17 `OrionMeteor` names `BuffDefinitions` 1449 `atlas_orion_meteor_ground` and 232; `GroundEffects`
159 (type 17) is `destruction_assets/meteors/meteor_ground.ao`, `loop`, ending `fadeout`. The BeamSweep and BeamBomb
collectors also push two row indices each (`0xe3`/`0xe4` = `MiscBeams` 227/228 `AtlasExileOrionFusionBeam` /
`AtlasExileOrionNukeBeam`, and `0xef`/`0xf0` = `MiscBeams` 239/240 `AtlasExileOrionBeamBombChargeBeam` /
`AtlasExileOrionBeamBombBeam`) into the `MiscBeams` table of `0x30`-byte rows (`0x14230aa10`, pushed with
`0x141e52fb0`).

## The geometry art chain

A geometry action does not name its art; it looks it up:

`GrantedEffects.SkillID` → client stat 6433 `skill_behaviour_variation` (wire id `0x1921`) → the `GeometryAttack` row
with that `Id` → its `Animation` and `HitEffect` (`MiscAnimated` rows) → `MiscAnimated.AOFile`.

| effects | `SkillID` = `GeometryAttack` | `Animation` → art | `HitEffect` |
|---|---|---|---|
| 7008 | 332 | 3667 `AtlasExileOrionSpammableBeam` `spam_beam.ao` | 3701 `Hit_FX_beam.ao` |
| 7012 | 333 | 3668 `...SpammableBeamFinal` `spam_beam_final.ao` | 3701 |
| 7019 / 7020 / 7021 | 342 / 343 / 344 | 3702-3704 `TripleBeam/triple_beam_01/02/03.ao` | |
| 7022-7024, 7025-7027, 7028-7030 | 345-347, 348-350, 351-353 | 3705-3713, the same with `_ice`, `_fire`, `_lightning` | |
| 7013 / 7014 | 344 | 3704 `triple_beam_03.ao` | |
| 7031 | 359 | 3729 `AtlasExileOrionCloneBeam` `clone_trap_beam.ao` | none |
| 7074-7081 (storm shockwaves) | 395 | 3820 `AtlasExileDeathZoneShockwave` `deathZoneShock.ao` | |
| 10941, 10967-10972 (sweeps), 10942 | 1 | none | none |

`MiscAnimated` 7622-7633 `DieBeamRing{Physical,Cold,Fire,Lightning}{1,2,3}`
(`Microtransactions/Rings/die_beam_ring/triple_beam_0N*.ao`) are a microtransaction ring's copy of the triple beams
(only the sound differs), not Sirus's art.

`Data/GeometryAttack.dat` (`data/geometryattack.datc64`) holds 1360 rows of 305 bytes plus a variable section and no
strings; `Animation`/`HitEffect` are `MiscAnimated` row numbers. `spam_beam.ao`, `triple_beam_0N.ao` and
`clone_trap_beam.ao` all carry the bone group `beam_length false jntBnd_beam aux_beam` (the first two also
`beam_flash false jntBnd_beam aux_circle2`), so the client stretches them; `spam_beam.ao` and `triple_beam_0N.ao` share
the rig `impact_beams/rig.amd` and mesh `impact_beams/spambeam.sm` and differ in material, default animation and
particles. None of them has a `MiscBeams` row; the Orion `MiscBeams` rows are 227 `AtlasExileOrionFusionBeam` and 239
`...BeamBombChargeBeam` (`fusion_beam.ao`), 228 `AtlasExileOrionNukeBeam` (`fusioned_nuke_beam.ao`) and 240
`AtlasExileOrionBeamBombBeam` (`orb_beam.ao`, `__col2` 700).

## The ordinary beam (7008 / 7012)

**Class `GeometrySpell`** (`ActionTypes` 807, `HASH16` 52470 `0xccf6`; `ActiveSkills` 1242 `geometry_spell`).
Factory `0x14128cd10` (the same property check), size 0x4a8. Ctor `0x141514b10`: shared ctor with `0xccf6`, reads
stat 6433 from the stat block (`0x141940aa0`) and hands it to `0x141967050` for the sub-object at `+0x318`; installs
`0x14353bc00`, then the main vtable `0x143444e98`, `+0xa8` `0x14323e408`, `+0x318` `0x143446c70`.

- `0x141967050` loads `Data/GeometryAttack.dat` and finds the row whose `Id` is the stat's value; with no row the
  sub-object has no geometry.
- The class builds a 0x248-byte Effect from the fixed resource `Metadata/Effects/Effect` on the caster and keeps the
  handle at `+0x378`. Its start slots are `0x141512d30` (no packet) and `0x141513080` (reads a flag byte: when set, two
  resource strings to `+0x358`/`+0x360` and two u32 to `+0x368`/`+0x36c`; when 0, the skill data through
  `0x141dc0bc0`). Both first fill the Effect with `MiscAnimated` `0x7a39632a` (row 2169 `IncursionNovasoulMovingCone`,
  `moving_cone.ao`) as the default.
- The sub-object's vtable slot 14 (`0x141514ea0`, string `GetHitEffectOrientationReference`) picks a random
  `HitEffect` entry and its orientation (modes 3-8: ContactPoint, random, target, InFront, RNG, SelfOnce).

The clips draw no beam: `beam_01`/`beam_02` have no particle or trail entries in `AtlasExile5.ao` (only voice and swing
sounds, on `R_wrist_jntBnd` / `L_wrist_jntBnd`), and the `.act` has no effect clause for them. With no endpoints the
live client draws only `spam_beam.ao`'s ring at the hand (`beam_flash`), no beam body.

## The barrage (8098 / 8099)

**Class `EmptyActionSpell`** (`ActionTypes` 732, `HASH16` 18594 `0x48a2`; `ActiveSkills` 1130). Factory
`0x1419bf0b0`, size 0x348, base ctor `0x1419cf930`, vtable `0x1434bbfc8`. `EmptyActionSpell2/3/4/5` (`0x1419c69e0`,
`0x1419c6840`, `0x1419c66a0`, `0x1419c6500`) build the name `"EmptyActionSpell"` + a number at run time, hash it, and use the same
base ctor and vtable: one class, several type numbers.

- Start (`0x1419cfab0`) appends `"_start"` to the name at `+0x330` and plays it by name (`0x1419cfcf0` on `+0x318`).
- Serialise / deserialise (`0x1419cf9b0` / `0x1419cfa20`): one byte at `+0x1d8`.
- No slot of its own creates an Effect or an object.

That last point is an exhaustive negative, not a sample: all 157 slots of `0x1434bbfc8` were intersected with the nine
effect/object-creation primitives (`0x141ec47e0` Effect ctor, `0x141f6e890` world insert, `0x141f6a910` MiscAnimated,
`0x141e52b30`/`0x141e53330`/`0x141e53420`/`0x141e544a0` collectors, `0x141e52fb0` MiscBeams, `0x141558e50` and
`0x1416063c0` hit FX) and the result is empty; the same scan does hit slots 157/161 of the BeamBomb derived table, so
the empty result is trustworthy. The class only builds clip names: slot 31 appends `"_start"`, slot 140 `"_end"`,
slot 153 `"_"` plus one character.

The damage carriers of the volley are `GrantedEffects` 7019-7030, and **their `_row` numbers are not their `StatSet`
numbers** — the three elements at thickness 3 are `_row` 7024 (`Cold3`, `triple_beam_03_ice.ao`), 7027 (`Fire3`,
`triple_beam_03_fire.ao`) and 7030 (`Lightning3`, `triple_beam_03_lightning.ao`); `_row` 7019-7021 are the physical
variants. Reading `StatSet` 7027 as "the cold row" is a trap: `StatSet` 7027 belongs to `_row` 7022 (`Cold1`).

Two server-side conditions decide whether those beams appear at all (live 2026-12-04):

1. **The action has to stay open for its cast time.** `0x1ab` makes the client resolve `GrantedEffects.Animation`,
   pick the `.act` entry and start the clip, so an `ActionEnded` in the same packet cancels the clip before it plays
   and nothing is drawn. `8098` is `CastTime` 2000 ms and `beam_03`'s trails run to 1.967 s; `8099` is 2500 ms and
   `beam_uber_03` to 1.506 s. End the action with `SendAfter` at the cast time, as `Monsters.MonsterSwingCore` does.
2. **The wire skill id has to index the client's own list.** The id is `0x4000 + index` into
   `MonsterVarieties` 8376's 36 `GrantedEffectsKeys`, and the client resolves the action's skill through it. A
   shorter server-side list shifts every later skill: with a 13-entry list `8098` went out as `0x4007`, which the
   client has mapped to `7020` (physical 2), so it played that skill's pose and drew no beam. The list the cast id
   and the sent skill table both use is `AtlasBosses.SirusEffects`; `Sirus.Native.BodyEffects` aliases it so the two
   cannot drift apart again.

Two more decide whether the blast geometry lines up with the pose (live 2026-12-05, the volley's blast times were
early and the beam left the hand before the cast pose reached it):

3. **Measure the clip's event times from the client's start, not the controller's `now`.** `0x1ab` starts the clip
   when the packet arrives, later than the tick that decided to cast. `monster_contact_clips` profile 1690 gives
   `beam_03` `length` 2000, equal to the 2000 ms cast time, so the client plays it unscaled and its blasts are the
   clip's own 0.841 / 1.098 / 1.370 s measured from that arrival. Add the send offset, or every blast lands early.
4. **A new action queued behind a running one starts late.** `TeleportOrion` (`6809`) is a 1000 ms action; sending
   the volley 0.5 s into it queues `8098` behind the teleport, and the client starts `beam_03` only once the
   teleport finishes. Schedule the volley from the end of that action, not from the moment it was ordered.

The picture comes from the `.act`'s effect clause, `on_act/beam_03/on_act_beam_03.ao`: an empty `SkinMesh`, bone groups
`curve_01..04`, `orbEmit`, `grd_Emit`, `blast`; `orbEmit.pet` at 0.617 s, `blast.pet` at 0.831 / 1.094 / 1.363 s
(next to `beam_03`'s three `*_beam_blast` events); `on_act.trl` on `curve_01..04` from 0.093 to 1.967 s, two segments
(`ground_bits.mat`, max 800 units; `chargeup_trail.mat`, max 1000 units, scale 8.32). The three blast positions are
all about 1.8 cells in front of the body. They are actor-local `beam_03` clip events, and the trails are attached to
`curve_01..04`; they follow the actor's cast-time facing, not a continuously tracked player position. The server's
8098/8099 damage simulation must therefore snapshot the facing vector at cast start and share the same fixed endpoint
between the beam effect and hit test. A `Track` target on these hits incorrectly turns this volley into a homing beam. The event positions are fixed in the actor-local clip (`beam_03`), and the
four trails are attached to the clip's `curve_01..04` bone groups; this is a forward-facing volley, not a homing effect.
A server hit simulation for 8098/8099 must snapshot the action's facing vector at cast start and use that same endpoint
for both the beam art and damage. Updating the endpoint from the player's later positions turns the volley into a
tracking beam the client animation does not describe.

## The apparition's whole kit (8379, 18 granted effects)

`MonsterVarieties` 8379 `AtlasExile5ApparitionDetached` grants 18 effects, and only three of them are the skills the
controller casts at the players. The rest are the machinery behind those three, plus two mechanics the server had not
used. Every row below is `_row` in `GrantedEffects`, read 2026-12-06.

| effect | id | `ActiveSkill` | cast | what it is |
|---|---|---|---|---|
| 10967 / 10968 / 10969 | `AtlasOrionBeamSweepNoFinalExplosionShort/Medium/Long` | 1569 `orion_beam_sweep` | 4200 ms | the sweep, three arm lengths (23/46/69 cells) |
| 10970 / 10971 / 10972 | the same three, `...Uber` | 1569 | 4200 ms | the level-85 twins, animation `51` instead of `15` |
| 10954 | `AtlasExilesOrionCreateGeysersSmall` | 1449 | 3500 ms | the fire geysers (`Geyser_small_01`) |
| 10956 | `AtlasExilesOrionCreateMeteorsSmall` | 1449 | 2170 ms | the lightning meteor shower (`meteor_shower_small_01`) |
| 9849 | `AtlasExileOrionSpawnGeysers` | 1377 `spawn_object` | 1000 ms | spawns the geyser objects the geysers erupt from |
| 7032 / 7033 | `AtlasExileOrionGeyserImpact` / `...Initial` | 1242 `geometry_spell` | 1000 ms | the geyser's own damage rows (30% phys→fire, 30%→lightning, `is_area_damage`) |
| 9685 / 9687 | `AtlasExilesOrionGeyserWaveSmall` / `...DoodadsSmall` | 1357 `execute_geal` | 1000 ms | the geyser's ground wave and its doodad variant, no stats of their own |
| 10945 | `AtlasOrionMeteorGroundEffect` | 1570 `orion_meteor` | 1000 ms | **permanent** ground fire (`atlas_orion_meteor_ground`) |
| 10946 | `AtlasOrionMeteorGroundEffectTemp` | 1570 | 1000 ms | the same ground fire with `base_skill_effect_duration` 6000, i.e. **6 s** and then it is gone |
| 5905 | `AtlasOrionFaceLastTarget` | 852 `face_last_target` | 10 ms | turns him to face the target; no art |
| 6832 | `AtlasOrionApparitionShield` | 1115 `add_buff_to_target` | 2000 ms | **`BuffDefinitions` 1464 `atlas_orion_immunity` — "You cannot be Damaged", 10 s** |
| 3629 | `SSMOrionApparitionSummonDeathZone` | 499 `summon_specific_monsters_on_self` | 1000 ms | summons the death zone (the `AtlasExile5Wild` storm rows) on himself |

Three of those are mechanics rather than helpers, and the server had used none of them:

- **10946 is not a duplicate of 10945.** Both place `atlas_orion_meteor_ground`, but 10946 carries
  `base_skill_effect_duration` 6000 in its stat set, so its ground lasts six seconds. The server had been placing 10945
  everywhere, which is the permanent row, so the apparition's meteors left fire that never went out. The patch that
  tracks the ground carries the effect that placed it, so the damage is read from that row rather than a fixed 10945.
- **6832 makes the apparition immune for ten seconds.** It is `add_buff_to_target` with `BuffDefinitions` 1464, whose
  description is "You cannot be Damaged" and whose category is `Protective Shield`. Nothing in the client casts it: the
  apparition's `.ot` has eleven states shared with the body and no phase machine, so the controller owns the timing. The
  stat is applied through `EncounterStats`, which is the layer `Combat` already tests for `base_cannot_be_damaged` (the
  Divine shrine's aura uses the same one) and which can change after the monster spawned — the monster's own
  `Mods.Effects` is fixed at spawn and cannot carry a timed shield.
- **3629 brings a storm of his own.** `SummonSpecificMonsters` with stat set 3638: `number_of_monsters_to_summon` 1 of
  `MonsterVarieties` 3284 `AtlasExile5DeathZoneApparition` at radius `-99%`, i.e. on the caster. That row's kit is the
  mobile storm's (3282) minus `10981`/`10982` plus `6835`, so it needs its own variety entry — the arena's two storm
  rows do not cover it.

`5905 AtlasOrionFaceLastTarget` (`face_last_target`, 10 ms, no art) is the turn before a skill: the action carries no
direction, so without it he fires at the player while still facing wherever he arrived from. The angle is
`atan2(dx, -dy)`, the expression the corridor's facing uses.

## The apparition's sweep (10941, 10967-10972)

**Class `OrionBeamSweep`** (card above; `ActiveSkills` 1569). The class adds three `Metadata/Effects/BeamEffect` handles
at `+0x340`/`+0x348`/`+0x350` (released by slot 4 `0x141419830`, kept by the copy ctor `0x141416e20`, which copies
`+0x358`/`+0x35c`/`+0x360`). `+0x358` and `+0x35c` are bone/attachment indices (`L_Weapon` and `R_Weapon`), not effect
ids: class deserialiser slot 87 (`0x141417ec0`) resolves `L_Weapon` into `+0x358` and `R_Weapon` into `+0x35c` (state 1
creates two `BeamEffect`s with `MiscBeams` 228 `0xe4` (`AtlasExileOrionNukeBeam`, `fusioned_nuke_beam.ao`); state 2
creates one with `0xe5`, which is **not** an Orion row — it is 229 `EnsnaringArrowTetheringBeam` (`snare.ao`). The
collector preloads only `0xe3`/`0xe4`, so the state-2 beam borrows the ensnaring-arrow art.
Its per-frame slot 36 (`0x141417120`), while the state at `+0x318` is 1, adds `dt` to `+0x360`,
calls `0x141d1b6e0`, looks up the `"Beam"` component on `+0x340`/`+0x348`, attaches one end (`comp+4`) to the caster
bone (`0x141e643b0` with `+0x358`/`+0x35c`) and the other (`comp+6`) to the ground target (`+0x31c`/`+0x324`), and
commits via `vtable+0xc0`. Class vtable `0x14337c8e0` overrides slot 153 to `0x1414174f0` and slot 161 to
`0x141419510` (plays `"nuke_beam_detonate"` on `+0x350`).

The base class's slots:

| slot | address | does |
|---|---|---|
| 31 | `0x141d1ad80` | start: reads stat 348 (`skill_art_variation`; 349 is `always_crit`) to pick the length L: 0 → 70, 1 → 23, 2 → 46, 3 → 69 cells (`0x1436ae80c`, `0x1436ae608`, `0x1436ae730`, `0x1436ae808`); **re-anchors the far end at caster + direction × L** |
| 35 | `0x141d1aff0` | per frame, fixed 0.1 s step |
| 40 | `0x141d1af20` | animation events: `stop_beam` (`0xa32e`) → state 2/4, `blast` (`0x8a6a`) → state 3 |
| 86 | `0x141d1b100` | writes 24 bytes: state, t1, t2, posX, posY, rate |
| 153 | `0x141d1af10` | sets the state at `+0x318` to 1 |
| 157 | `0x141d1b230` | every 0.1 s solves the two arm tips (`0x141d1b6e0`): the action's position turned about the caster by ±75° × (1 − elapsed / rate) (`0x1436ae828` = 75.0, `0x1436ada7c` = π/180) |
| 161 | `0x141d1bc40` | the sweep after `blast`: radius = stat / 100 × 35 |

Slot 153 is the only writer of state 1 and has no direct caller.

**The daemons.** `double_beam_hands_01`'s `daemon1` / `daemon2` events (model `(∓559.0, −160.5, 0)`, 11.2 cells apart)
and `blast` (`(0, −753.9, 0)`, 7.5 cells ahead) carry no data. `GrantedEffects` 8614/8615
`AtlasExileBoss5BeamTargetDaemon1/2` (`SkillID` 53/54, `ActiveSkills` 1174 `move_daemon`, no animation) drive
`MonsterVarieties` 8387/8388 `AtlasExiles5BeamTargetDaemon(2)` (`InvisibleFire.ao`, `NoAi.ais`); `MoveDaemon` rows 52/53
(Id 53/54) name those varieties with `__col5` +90 / −90. **Class `MoveDaemon`** (`ActionTypes` 758, `HASH16` 35726
`0x8b8e`): factory `0x1412d6a80`, size 0x328, vtable `0x14356dc78`; it reads `Data/MoveDaemon.dat` by stat 6433 into
`+0x318`, serialises one byte, and its slot `0x141cbdff0` only moves and turns the daemon by the offset at `+0x1f0`
(X negated when the entity's mirror flag is set). The daemons' `.ot` files have no client block and their
`Animated` model is `Metadata/Monsters/Daemon/Daemon.ao`. The apparition's sweeps have `SkillID` 1, whose
`GeometryAttack` row names no art.

**What each apparition skill actually draws** (live 2026-12-05). The sweep's arms are drawn by the class itself, and
when the last arm lands the class detonates at the meeting point: `nuke_beam_blast.ao`
(`default_animation` `blast`, bone groups `explosion`/`crack`/`cyl`, particle `nuke_blast.pet`) is the explosion art.

**The meeting point is the caster's, not the player's.** Slot 31 re-anchors the far end at caster + direction × L
(the L of `skill_art_variation`, table above), and the direction is the cast's own, read once. The player's position
after the cast never enters the geometry, so a server-side hit or blast placed on the player's cell is a tracking
explosion the client never draws: it follows the player, and whenever the player stands further away than L it also
sits behind the real meeting point. Place both on the anchored cell. The three sweep rows are the three lengths —
`10967`/`10970` short 23, `10968`/`10971` medium 46, `10969`/`10972` long 69 — so the row that is cast already says
how far out the arms converge.

None of the six rows this apparition owns explodes. `10941 AtlasOrionBeamSweep` is the full skill, but it is not in
`MonsterVarieties` 8379's `GrantedEffectsKeys`, so the client's actor does not own it and naming it in an action plays
nothing; the six it does own are all `...NoFinalExplosion...`, and the name is literal (their `GrantedEffectStatSets`
carry `is_area_damage` alone, while `10941` also carries the final-blast stat). The detonation therefore has to come
from the server, timed to the end of the class's second pass — `CastTime` 4200 ms — and placed on the anchored cell.

The two ground-effect casters are separate skills with their own art, and neither is the maze's slam meteor:

| skill | `Animation` | `.act` clip | contact | length | art |
|---|---|---|---|---|---|
| 10954 `AtlasExilesOrionCreateGeysersSmall` | 32 `SpellAreaOfEffectFire` | `Geyser_small_01` | 1146 ms | 3500 ms | `doom_geyser.ao` (`OrionGeyserObject.ot`: 5-state Transitionable, `geyser_unstable` → `geyser_explode` → `geyser_idle` → `geyser_end`) |
| 10956 `AtlasExilesOrionCreateMeteorsSmall` | 34 `SpellAreaOfEffectLightning` | `meteor_shower_small_01` | 240 ms | 2166 ms | `destruction_assets/meteors/meteor_rain.ao` (`default_animation` `meteor_01`, `contact` at 1.92 s) |

`maze_meteor_incoming.ao` belongs to the maze's blocking slam (`blocking_slams/meteor/rig.amd`) and is not the
falling body of either skill: reusing it drops one oversized slam sphere on every one of the five or nine spots.
The meteors land almost immediately (240 ms) while the geysers erupt just over a second in, so a single shared
delay puts one of the two visibly out of step.

**The geyser is a state machine, not one clip.** `death_geysers/rig.amd` lists six animations in this order:
`geyser_area_wave`(0), `geyser_end`(1), `geyser_explode`(2), `geyser_idle`(3, loop), `geyser_start`(4),
`geyser_unstable`(5, loop). The AO's `default_animation` is `geyser_start`, whose only particles are
`geyser_start.pet` / `geyser_start_cyl.pet` on the `crack` / `cyl_grd` groups — the red ground marks. The erupting
column is a later state: `geyser_explode` fires `geyser_detonate.pet` and `geyser_beam_detonate.pet` on `line`, and
`geyser_idle` (a loop) holds the column with `geyser_beam_idle.pet` plus `geyser_detonate_idle.pet` on `crack` and
`geyser_beam_cyl_idle.pet` on `cyl_grd`. `OrionGeyserObject.ot` drives exactly that progression through its
Transitionable states (`on_transition_to_2` → `geyser_unstable`, `3` → `geyser_explode`, `4` → `geyser_idle`,
`5` → `geyser_end`). A server-side geyser therefore has to send a clip switch per state; starting the AO and leaving
it on its default clip shows only the ground marks and never the column.

## The clones (10147, 8100 / 8101, 7031)

8100/8101 use **`EmptyActionSpell2`** (`ActionTypes` 811, `HASH16` 7582 `0x1d9e`), the barrage's class: it plays the
clip and draws nothing. The client's own signal is `identify` at 3742 ms (`Trap_Beam_Signal.epk` and `flash_beam.ao`,
[sirus.md](sirus.md#the-object-types)). The six `clone_beam_blast` events have no hook in the `.ot` and no `.act`
effect clause.

`GrantedEffects` 10147 `AtlasExilesOrionCreateClones` is a `GeometryTrigger` with `SkillID` 101; `GeometryTrigger`
Id 101 names `GrantedEffects` 9851 and has no `GroundMarker`.

The clone model is `AtlasExile5_BeamClone.ao` (13 clips, `default_animation` `trap_beam_01`, the body's rig, mesh
`TheOrionExile.sm`, no beam bone group); `OrionBeamBombClone.ot` animates it, plays
`teleporting/orion_teleport_movement.ao` and three packs on spawn, and `Delete()`s after `fade_out`.
`atlasexile5influence.ao` carries the same six `clone_beam_blast` times in its `clone_beam_start_01`.

The clones' beam is 7031 → `GeometryAttack` 359 → `MiscAnimated` 3729 `clone_trap_beam.ao`: rig
`clone_trap_beam/rig.amd`, `default_animation` `clonetrap_beam`, mesh `clonebeam.sm`, bone group `beam_length`,
particle `clone_trap_beam_length.pet` on it, sound `TripleBeam3`, screen shake 13 / 0.4 s. The apparition's model is
`AtlasExile5Apparition.ao`.

## The corridor (10948)

**Class `OrionCorridorBlast`** (card above; `ActiveSkills` 1571). Base slots:

| slot | address | does |
|---|---|---|
| 31 | `0x141d1df90` | start: when the target cell at `+0x318`/`+0x31c` is non-zero it is kept; otherwise it steps 0 to 2π by 10° and takes the first cell the room check (`0x141d888f0` ≥ 3) allows within 60 cells of the target (squared distance < 3600); sets `+0x334` = 1 |
| 40 | `0x141d1e3d0` | animation events: `0xa37a` `create_corridor` → slot 158, `0xc1a4` `beam_left` → slot 161 side 0, `0xdbed` `beam_right` → slot 161 side 1, `0xd9cf` `finish` → slot 160; others to the base `0x1419e9d30` |
| 158 | `0x141d1e460` | direction `+0x324`/`+0x328` = origin − boss position; length `+0x320` = \|direction\| + 75 cells; timer `+0x330` = 0.3 s |
| 157 | `0x141d1e280` | per frame: when the timer runs out, a segment query (`0x141d22fc0`, half width 1.0) from the boss to the corridor's end; a hit calls slot 159 with 32 |
| 161 | `0x141d1ea00` | a segment query (`0x141d235b0`); a hit calls slot 159 with 33 (left) / 34 (right) and derives a child action at the corridor origin |
| 159 | `0x141d1e8f0` | sends the damage record (`0x141ea0c60`) once, guarded by `+0x32e` |
| 160 | `0x141d1e9f0` | sets `+0x32e` only |
| 86 | `0x141d1ec20` | serialise: the parent string (`0x141dc09a0`), then `u32` length (`+0x320`), `vec2` direction (`+0x324`/`+0x328`), `u8` ×3 (`+0x32c`/`+0x32d`/`+0x32e`), `u32` timer (`+0x330`), `vec2` landing cell (`+0x318`/`+0x31c`) |
| 87 | `0x141d1edb0` | deserialise: the same fields in the same order (the parent's own read is guarded by `+0x11e` == 0) |

**The landing cell cannot be sent by the server.** `0x1ab`'s reader (`0x141fe4290`) stops after the skill id and
the sequence and never consumes a payload, so a server that appends the corridor's own bytes tore the packet stream
and the client died on the next action (live 2026-12-05). Slots 86/87 are the action's own serialisation, read only
for an action the **client** builds itself (`+0x11e` == 0), so the server cannot use them either. The server
therefore casts first and then overrides the client's own choice with a later teleport: slot 31 picks a cell, slot 158
teleports the actor there on the clip's `create_corridor` contact (461 ms), and the server's own teleport right after
that is the last position the client sees.

Two of those slots fix the geometry, and the server has to mirror them (`Sirus.Combat.cs`, `Corridor`): slot 31
centres its 10° scan on the action's own position `+0x130` (not on the targeted entity) and stores the cell it picks
in `+0x318`; slot 158 then teleports the actor to that cell (`0x141e34540`), faces it back down the corridor
(`0x141e35920`) and measures `length` from where it now stands. The corridor is therefore `|origin − him| + 75` long
and always ends 75 cells past the origin: **he stands at the mouth and the player is put at the far end**, not the
other way round, and the eight throws run from the mouth at whatever slot 161's segment queries find.

The damage is guarded, not per-beam: slot 159 tests `+0x32e`, sends one record through `0x141ea0c60` and then calls
slot 160. Whichever query fires first — the 0.3 s corridor sweep of slot 157, or any one of the eight `beam_*`
queries — takes the corridor's single hit, and `finish` closes the class. The travelling thing of each throw is
likewise not a server object: slot 161 ends by deriving a child action (slot 163 `+0x518` returns it, its `+0x130` is
written to the corridor origin and it is run), so each `beam_left`/`beam_right` spawns its own child at the origin.

No slot creates an Effect or an object, and `beam_barrage_01` has no `.act` effect clause. That is what puts the
corridor's two halves on the server: the wall objects its collector only *preloads* (`MiscObjects` 352/353
`OrionBlockingWall1/2`, `blocking_01/02.ao`) and the orb each `beam_*` throws (`Projectiles` 857
`Metadata/Projectiles/AtlasOrionCorridorBlast`, `death_projectile/death_projectile.ao` — `proj` is the orb and its
trails, `impact` the `xplod.pet` burst, 800 units/s). Nothing else draws either, so a server that only sends the
action shows the swing and an empty corridor. The corridor's projectile is
`Projectiles` 857 `Metadata/Projectiles/AtlasOrionCorridorBlast` (`death_projectile/death_projectile.ao`, loop
`proj`, impact `impact`, speed 800). `MiscAnimated` 3692 `AtlasExileOrionCorridorNuke` is `corridor_slash_01.ao`.
`corridor_nuke.ao` has no `MiscAnimated` row.

### The wall objects are real object types, not effects

`OrionBlockingWall1/2` (`Metadata/Monsters/AtlasExiles/OrionArenaObjects/`) are **MonsterVarieties-free** object
types: their `.ot` chain is `Metadata/Utility/InanimateObject` > the type, with the components `Positioned`,
`Pathfinding`, `Stats`, `Buffs`, `Life`, `Animated`, `Transitionable`, `StateMachine`, `TriggerableBlockage`,
`Render`. That last component is what blocks, and it is the only way to block: an effect object with
`blocking_0x.ao` draws the rock and stops nothing.

Two things about the create follow from the `.ot`:

- **The type hash must be one the client's own register holds.** The register is built from its dat tables
  (`0x141ec8170`), so a labyrinth door's path is *not* in it and the create throws "Unknown object type"; the wall
  types are, because the collector's `MiscObjects` 352/353 name them.
- **The `StateMachine` component carries one shared state** (`define_shared_state = "detonate"`), and the client
  compares its count with the server's: a create that does not carry the type's own list throws "Number of shared
  states is different on client and server!". The `TriggerableBlockage` is read by `0x141e47880` as a `u8` blocked
  flag (and, only while blocked, a section count).

The `.ot` also fixes the animation. `Transitionable` has `num_states = 3`: **`on_transition_to_2` plays `start` and
queues `loop`**, `on_transition_to_3` plays `end`, and `Animated.on_end_end`/`on_end_detonate` delete the object.
So an object *created at* state 2 never runs the handler and draws nothing, and a transition to 2 draws the `start`
clip — the wall coming up through a burst of debris. The original shows no such burst (its walls stand and later
vanish), so the server creates the object at state 1 and sets the animation to `loop` directly (the rig
`blocking_slams/rig.amd` lists `detonate`(0), `end`(1), `loop`(2), `start`(3), `wait`(4); `wait` is the default).
Removal is the server's own: the `end` clip is the collapse, so the object is deleted rather than transitioned.

### The corridor's ground fire and its orbs

The ground fire is `death_carpeting_wave.ao`'s `wave` — the dark red lava sheet with the glow through its cracks
(frame-checked, `Tools/re/out/sirus/HANDOFF.md`). The neighbouring files are different things and each was tried in
its place: `death_carpeting.ao` is the carpet **bomb's** impact (one-shot, three lava balls), `doom_geyser.ao` is the
apparition's erupting column, and `deathzone.ao` is the arena-wide collapse storm.

The orbs run **fixed routes parallel to the walls**, alternating between two lanes — that is what the clip's
`beam_right`/`beam_left` events are, and aiming them at the player is not what the original does. The route's
collision radius is the row's own (4 cells).


## The maze (10949-10953)

**Class `OrionCircleMazeBlast`** (card above; `ActiveSkills` 1572).

- **Preparation `0x141d1c420`** (the duration code is at `0x141d1c4a0`): reads client stat 10845
  `orion_circle_maze_number_of_circles` into `+0x378` (N), and sets `+0x348` = (client stat 360
  `skill_effect_duration` + N × client stat 3250 `secondary_skill_effect_duration`) / 1000 s.
  The centre `+0x370`/`+0x374` is the position of the entity named `apparition` (the global
  `AtlasExile5ApparitionDetached.ot` sets), or the action's `+0x130` when there is none.
- **One ring `0x141d1d060`:** picks the art by N: 1 → 3779, 2 → 3780, 3 → 3781, any other N → 3690
  `maze_meteor.ao`; builds it at the centre through `0x141f6a910` and keeps the handle at `+0x380` (only the last).
- **States** `+0x328`, advanced 0 → 5 by `0x141d1d4e0`, run per frame by `0x141d1cb40` (timer `0x141d1cfa0`):

| state | does |
|---|---|
| 0 | waits 0.5 s (`+0x34c` accumulates) |
| 1 | builds a ring every 0.2 s (`+0x330`) until N are built (`+0x338`) |
| 2 | builds the warning object (`MiscAnimated` 3734, `0xa0b5ffea`) at the centre with radius 20 × N and state `meteor_incoming`; queries a square of half width 20 × N + 5 − 1 (5 is the int at `0x143a6ae58`); leaves when 1.0 s or less is left |
| 3 | clones itself with `+0x351` = 1 (its own centre) and builds a ring for the clone |
| 4 | interval 0.15 s; releases the warning object (`+0x388`) |
| 5 | sets bit `0x10` of `+0x122`; releases the last ring |

- `0x141d1d430` (can start) refuses while a nearby action is an `OrionBeamBomb` (`0x3489`).
- Serialisation (`0x141d1d940` / `0x141d1dab0`): u32 state, u8 flag (`+0x351`), u32 duration, u32 elapsed, then
  u32 x, y of the centre when the flag is set (the reader then builds a ring at once), then the shared entity block
  (`0x141dc09a0` / `0x141dc0bc0`), and a second one in states 2 and 3.
- Clone `0x141d1be20`; cleanup `0x141d1c640` releases `+0x380`/`+0x388`.

### What the maze's art actually is

The `MiscAnimated` rows carry a radius in their last column (`__col4`): 3779/3780/3781 `meteor_100/150/200.ao`
have 0 (the art carries its own), 3690 `maze_meteor.ao` has 200 (20 cells), 3691 `maze_meteor_impact.ao` has 400
(40 cells) and 3734 `maze_meteor_incoming.ao` has 500 (50 cells).

The ring art's own size comes from its particles: `meteor_wind_100/150/200.pet` scale to 163/258/470 units, so the
rings stand 16, 26 and 47 cells out, and `meteor_head_*.pet` is a 112 unit sphere (an 11 cell ball) drawn with
`nuke_Base.mat` — the blue shell that falls is that head, not a wall.

`ExitHere.ao` (3733, `AtlasExileOrionCircleMazeGateway`) has **no `SkinMesh` at all**: its only content is
`axisboxes.pet` on the `axisBoxes` bone group, so it is a marker and never the flare a player sees. The visible gate
is `maze_warp.ao` (3778, `AtlasExileOrionCircleMazeTeleportTo`, the `teleport.amd` rig); `warp_down.ao` (3777) is the
teleport's other half.

**The client plays the maze; the server only hands it the action.** Sending the skill as an action (`0x1ab`) starts
`OrionCircleMazeBlast`, which plays `meteor_maze_01` (3500 ms, `create_maze` at 461 ms) and builds the ring, the
warning and the meteor itself. A server that sends the pose only and draws the ring, the warning and the impact
itself plays the descent twice and leaves fire everywhere (live 2026-12-05). What the server keeps is the **wall
rank** (`OrionBlockingWall1`, a real object with `TriggerableBlockage`, which is the only thing that blocks), the
gate and the hit.

**The wall rank has to leave a lane by distance, not by angle, and the client blocks by its own hull.** Two facts the
live runs settled (2026-12-06), both of which had the maze sealed:

- A wall's hull closes a couple of cells around its centre, so skipping an angular arc never cleared the way out: the
  walls standing *outside* the arc still filled it. A flood fill over the barrier cells measured **261 cells inside a
  lane that was meant to be open**, and the reach from the centre stopped at 14.4 cells against a ring at 16. The rank
  is therefore built by distance to the exit lane's centre line — no wall whose centre lies within half the lane's
  width of that line — on every ring, so the openings line up into one radial corridor.
- `TriggerableBlockage`'s `blocked` byte is what the client blocks with, and it comes from the object's own hull.
  Removing cells from the server's `DoorBarriers` changes only the server's walk estimate; the client never sees it,
  so the same maze read "WAY OUT OK" server-side while the player could not move. Both have to agree: the wall must not
  exist where the way out is, rather than exist and be unblocked after the fact.

## The meteor (10942-10946)

**Class `OrionMeteor`** (card above; `ActiveSkills` 1570, used by all of 10942-10946). Members: `+0x130`/`+0x134` the
landing cell, `+0x320` "position given" byte, `+0x328` the meteor's handle, `+0x330` a callback.

| slot | address | does |
|---|---|---|
| 87 | `0x14141a3f0` | reads u8 → `+0x320`; when non-zero, i32 x, y (cells) and builds the meteor at once, then the shared block |
| 86 | `0x141d1f720` | the writer (the same layout) |
| 153 | `0x141d1f6c0` | when no position was given, clones itself onto the target and lets the copy build |
| 157 | `0x14141aa00` → `0x141d1f330` | builds `MiscAnimated` `0x7f254406` (3622 `Meteor_Rain.ao`) at the landing cell through `0x141f6a910`, one per action; orientation 0 when stat 349 is non-zero, else π/2 − jitter (±0.25 rad) + atan(300 / distance) |
| 158 | `0x14141ab20` | hit effect `0x1fbc41d` (3699 `Hit_FX.ao`) |
| 159 | `0x14141a660` | radius r = 20 × (client stat 5521 `total_skill_area_of_effect_radius_+%_including_final` + 100) / 100 cells, truncated; collects entities in landing cell ± (r + 5 − 1) (`0x1400f0cf0`, kind 23; `0x141d23ba0`), pairs each with the action's damage entry (`0x14193f690`), settles (`0x14193f8c0`), then builds the crater `0xa56ea289` (3623 `impact_Large.ao`) scaled to r |
| 38 | `0x141d1f220` | compares entity distances to the landing cell |

The listener table at `+0x318` (`0x14337b358`) calls slot 159 from its slot 9 (`0x141d1f630`) when animation event
`0x9b8d` arrives. `Meteor_Rain.ao` (rig `destruction/meteor_rain/rig.amd`, clip `meteor_01`) holds the whole meteor:
`MeteorWarning` at 0, `meteor_incoming.pet` at 0, `meteor_wind.pet` / `meteor_head.pet` at 0.35 s, `MeteorWhoosh`
at 1.54 s, contact 1.92 s, `meteor_grd.pet` at 1.92 s, trail `meteor_trl.trl` 0.35-1.95 s, screen shake at 1.90 s.

**The triggers.** 10141, 10145, 10146, 10956 and 10957 use `ActiveSkills` 1449 `geometry_trigger` (**class
`GeometryTrigger`**, `ActionTypes` 959, `HASH16` 10221 `0x27ed`; factory `0x1412d1e00`, size 0x3c8, vtable
`0x1434480e8` after `0x14353a728`). The factory reads `Data/GeometryTrigger.dat` by stat 6433; start `0x141516100`
builds an Effect from a random `GroundMarker` of that row with a random yaw, end `0x1415159e0` plays `end` and fires
event 56827. When its deserialiser gets a position it spawns `MiscAnimated` `0xe89e6877` (2827
`CascadingTriangleSlamEffect`, `triangleSlam.ao`), scaled 32 × stat / 100 cells.

| effect | `SkillID` = `GeometryTrigger` Id | that row's `GrantedEffect` | `GroundMarker` | `__col3` / `__col4` |
|---|---|---|---|---|
| 10141 `AtlasExilesOrionMeteorArena` | 91 | 10945 | empty | 60 / 10000 |
| 10145 `AtlasExilesOrionMeteorRectangle` | 100 | 10942 | empty | 20 / 2000 |
| 10146 `...MeteorRectangleInfluence` | 103 | 10943 | empty | 20 / 2000 |
| 10956 `AtlasExilesOrionCreateMeteorsSmall` | 134 | 10946 | empty | 12 / 800 |
| 10957 `...CreateMeteorsSmallDaemon` | 139 | 10946 | empty | 8 / 800 |

Only 38 of the 490 rows have a `GroundMarker`; none of these does.

## The beam bomb (10973 / 10974)

**Class `OrionBeamBomb`** (card above; `ActiveSkills` 1574). Members: `+0x328` state (0/2/3/4), `+0x32c` a count of
nearby entities, `+0x360` an animation clock, `+0x368` the main countdown, `+0x370` an object handle, `+0x380` a
second countdown, `+0x384` the rotation angle.

| slot | address | does |
|---|---|---|
| 31 | `0x141d18c90` | stores the entity's animation clock; counts nearby entities whose 16-bit tag is `0x9b8d` into `+0x32c` |
| 35 | `0x141d19020` | the per-frame state machine |
| 41 | `0x141d18da0` | 2 → 3: computes the beam's target and orientation (`0x141d19910`) and sends event 29 to the entity at `+0x128` (`0x141ea0c60`) |
| 74 | `0x141d191b0` | releases `+0x370` |
| 86 / 87 | `0x141d1a520` / `0x141d1a780` | serialise / deserialise |
| 138 | `0x141d18af0` | clone (0x390 bytes) |
| 153 | `0x141d18ea0` | start |
| 159 / 162 | `0x141d19710` / `0x141d1a130` | the two cycle actions |
| 160 / 161 | `0x141d19bc0` / `0x141d19f10` | wrap-up / intermediate phase |

- State 2 (charge) counts `+0x368` down, then calls slot 159 (`0x141d19710`, ray-collects targets along `+0x330` vector) every 0.1 s; with no tagged entity nearby it ends at once. Slot 41 (`0x141d18da0`) transitions 2 → 3 on event: calls `0x141d19910`, which spawns `OrionArenaObjects/OrionBeamBomb`, computes ray length via `0x141d880a0`, writes `len + 10` into the Animated sub-object `+0x290` (and `-(len + 10) * 7.8125` into `+0x2b4`), and sends event `0x1d` (29).
- State 3 → 4: slot 160 (`0x141d19bc0`) clones the action, sets the clone's state `+0x328 = 4`, transfers `+0x370`, calls slot 161 (`0x141d19f10`, reads stat `0x168` into `+0x380` and computes target angles), and advances self to state 5 (`event 0x1e`).
- State 4 (rotate) counts `+0x380` down, adds `0.17453292` rad (`10°`) per second to `+0x384`, and every 0.1 s calls slot 162 (`0x141d1a130`, ray-casts `130.43478` units along target directions); when `+0x380 <= 0` it sets bit `0x10` of `+0x122` and ends.
  **The rate is the trap**: a server-side copy of the arms that turns faster than this drifts ahead of the beams the
  client draws, and because the error grows from zero it looks correct for the first moment of a cast and wrong later
  — which reads as "sometimes misaligned" rather than as a constant offset. The arms also pivot on the actor's own
  position, since the beams hang off his hand bones and travel with him; a pivot fixed at the cast cell leaves the
  damage geometry behind as soon as he moves. Both were live 2026-12-06 (the server was turning at 0.32 rad/s).
- **Derived class overrides (`0x1433801b8`)**:
  - Slot 157 (`0x141415aa0`): spawns `OrionBeamBombClone` objects into `+0x390`.
  - Slot 160 (`0x141415d90`): calls `0x141d19bc0`, spawns explosion `0xd12f4149` (`MiscAnimated` 3774 `maze_meteor_impact.ao`), sets `fade_out = 1` on all clones in `+0x390`, and clears charge beams in `+0x3a8`.
  - Slot 161 (`0x141416320`): calls `0x141d19f10`, then creates one `Metadata/Effects/SleepableBeamEffect` per target direction (stored in `+0x3c0`) with `MiscBeams` index `0xf1` (241), attaches `comp+4` to `+0x130`, and plays `"start"` → `"loop"`.
  - Slot 36 (`0x141415460`): per frame in state 4, rotates `+0x3d8` by `0.17453292` rad/s, updates `comp+6` on each beam in `+0x3c0`, and rotates `+0x370`.
  - Slot 163 (`0x141416b80`): plays hit effect `0x1fbc41d` (`Hit_FX.ao`) via `0x141558e50`.
- Serialisation (`0x141d1a520` / `0x141d1a780`): `u8 state (+0x328)`, `u8 target_count (+0x32c)`, shared block if `state != 4`, then if `state != 0`: `i32 posX/Y`, `target_count` × `(i32, i32)` target pairs, `u8 (+0x32d)` in states 1..3, `f32 (+0x368)` in states 2..4, `(f32 +0x368, f32 +0x384, +0x370 Animated)` in states 3..4, and `f32 (+0x380)` in state 4.

`OrionBeamBomb.ot` animates `Orion/beam_core.ao` (bone groups `root`/`aux_line`, `beam_core/idle.pet` +
`start_once.pet`, `Core.loop.ogg`, all at 0, no contact), plays `idle` after `start` and deletes itself after `end`;
`no_serialise`, `object_size 0`, not blocking. The debuff is `BuffDefinitions` 1525 `orion_beam_bomb_slow`
(`BuffLimit` 8, visual 1268). `clone_beam_start_01` carries four `on_act/beam_03/cloneBeam.trl` trails (arms 0.144 to
0.52 s, hands 0.658 to 1.38 s); the Uber clip has none.

## The storms (6833-6837, 7074-7081)

The auras use `ActiveSkills` 1116 → **`AddBuffToTarget`** (`ActionTypes` 720, `HASH16` 28130 `0x6de2`): factory
`0x14198e350`, size 0x318, vtable `0x1434cb088`, no slot of its own. It reads stat 12731 (play speed) and plays one
animation on the caster through the base start `0x1419e9840`; it creates no object and selects no targets. The
shockwaves 7074-7081 are `geometry_spell` (`GrantedEffects` `SkillID` 395 → `deathZoneShock.ao`, above). The storm
itself is the monster's `OrionDeathZone.ao` ([sirus.md](sirus.md#the-storms)).

## Still open

All static client questions on the five `Orion*` classes and their art chains are resolved below; only runtime-only measurements (storm damage radius/lifetime and maze wall server duration, tracked in [sirus.md](sirus.md#still-open)) remain open.

### Resolved in 3.29.3c static RE

- **Class ctor branch (`0x36c`, `0x14c`, `0x35a`)**: `Stats` rows 875 (`is_remote_mine`), 331 (`is_trap`), 857 (`is_totem`); monster/Sirus actors return 0 and take the `Orion*` branch.
- **Actor animation during `Orion*` actions**: `OrionBeamSweep` (`0x141d1ad80`) and `OrionCorridorBlast` (`0x141d1df90`) call the base start `0x1419e9840`, which reads `GrantedEffects.Animation` via `0x14193e130` and sends the `Animation.Id` keyword (e.g. `DoubleStrike`, `SpellAreaOfEffect`) to `.act`; `OrionBeamBomb` (`0x141d18ea0`) bypasses `0x1419e9840` and animates `OrionBeamBomb.ot` (`beam_core.ao`) directly.
- **Beam bomb beams**: Derived class `0x1433801b8` creates `OrionBeamBombClone` objects in `+0x390` (slot 157 `0x141415aa0`), `Metadata/Effects/SleepableBeamEffect` rotating beams (`MiscBeams` `0xf1`) in `+0x3c0` (slot 161 `0x141416320`), updates their endpoints per frame (slot 36 `0x141415460`), and clears charge beams in `+0x3a8` + triggers `fade_out` on clones in slot 160 (`0x141415d90`).
- **Maze ring blocking**: `OrionBlockingWall1/2` (and `OrionBlockingWallExpode1/2`) carry `TriggerableBlockage` (`save_as_diff = true`, `object_size = 1`, `Transitionable` 3 states); the `MiscAnimated` rings (`meteor_100/150/200.ao`) are visual particle emitters only.
- **Event `0x9b8d`**: `0x9b8d & 0x7FFF = 0x1b8d`, the 16-bit hash of `"contact"` with the high event flag bit set.
- **Beam length (`+0x290`)**: `0x141d19910` (in `OrionBeamBomb` 2 → 3) calls `0x141d880a0` and writes `len + 10` into the `Animated` sub-object `+0x290` (and `-(len + 10) * 7.8125` into `+0x2b4`), which `0x141e37db0` copies into `beam_length` (`+0x22c`) each frame.
- **`0x30`-byte collector rows (`0xe3`/`0xe4`, `0xef`/`0xf0`)**: `0x14230aa10` indexes `Data/MiscBeams.dat` (loaded by `0x1412e0450`) → rows 227/228 (`AtlasExileOrionFusionBeam`/`AtlasExileOrionNukeBeam`) and 239/240 (`AtlasExileOrionBeamBombChargeBeam`/`AtlasExileOrionBeamBombBeam`).
- **Maze `+0x350` writer**: Class vtable `0x14337b8d8` slot 159 (`0x141419990`) sets `+0x350 = 1` during the 0 → 1 transition.
- **`OrionBeamBomb` 3 → 4 and serialised layout**: See [The beam bomb](#the-beam-bomb-10973--10974) above (`0x141d19bc0`, `0x141d19f10`, `0x141d1a130`, `0x141d1a520`/`0x141d1a780`).

## Sources

- the code: the 3.29.3c release executable, read with Ghidra (read-only project) and `pefile` + `capstone`
  ([tooling](../re/tooling.md));
- tables (`client.db`): `ActionTypes` (`HASH16`), `ActiveSkills`, `GrantedEffects` (`SkillID`), `GeometryAttack`,
  `GeometryTrigger`, `MiscAnimated` (`HASH32`), `MiscObjects` (`ObjectHASH32`), `MiscBeams`, `GroundEffectTypes`,
  `GroundEffects`, `Projectiles`, `BuffDefinitions`, `MoveDaemon`, `Stats`.
