# The Searing Exarch — per-skill repair notes

Scope: the level-84/85 Searing Exarch fight (`CleansingBoss`, `MonsterVarieties` 9588/9589) as implemented by
`SearingExarchFight` in `Modules/Core/Game/Monster/EldritchBossFights.cs`. Evidence classes follow the RE-database
discipline: **read-in-build** (table row or file string), **derived** (arithmetic on read-in-build data),
**inferred** (reasoned link, stated with its reasoning), **not-established**, and **LOW** (placeholder kept for
live calibration). Detailed tables live in `notes/A`–`notes/E`; community/video observations in `notes/D` and
`notes/F`.

## Evidence sources

- `data/client.db` (3.29.3c, 1000 decoded tables): `GrantedEffects`, `GrantedEffectStatSets`, `ActiveSkills`,
  `ActionTypes`, `GeometryAttack`, `MonsterVarieties`, `BossDefinitions`, `BuffDefinitions`, `NPCTextAudio`,
  `CleansingFireWall` 1–5, `MapDeviceRecipes`, `monster_*` clip tables.
- Client archive (read-only, nothing committed): `CleansingBoss.act/.ao/.ot`, minion `.act/.ao`, effect `.ao/.epk`.
- Public sources: poewiki (skill text, Uber changes), PoEDB (damage rows, buff stats), official forum threads
  3818910 (circular visual / square damage region) and 3329899 (two separate Searing Rune debuffs).
- Video frames: `notes/F-video-frames.md` (Bilibili sample frames, 2022–2026).

## Naming

- **The Maven** is the purple-beam helper in the Rolling Meteor phase, not the boss (`CleansingBossMavenZap`,
  `maven_projectiles_to_destroy` keep the Maven spelling). The boss is **The Searing Exarch** (`CleansingBoss`);
  **The Eater of Worlds** is the separate blue boss.
- Voice-line mapping (from `NPCTextAudio` ids, corroborated by in-game subtitles):
  `CleansingFireFirebug*` → "Annihilation!", `CleansingFireLantern*` → "Incineration!",
  `CleansingFirePush*` → "Cleansing!" (Push Flame Wall), `CleansingFireExtraA*` → "Disintegration!" (Flame Wall),
  `CleansingFireEpicMagic*` → "The fires of a thousand suns!". The 2022 video chapter labels are swapped; do not
  use them for skill mapping.

## Repair priority

| # | Skill | Effect(s) | Priority | Status in this PR |
|---|---|---|---|---|
| 1 | Incineration (Lantern) | 8251 → 7396 / 7397 | P0 | implemented; damage/timing/radius from tables |
| 2 | Annihilation (Bug Barrage) | 8250 → 4563 | P0 | implemented (42 contacts, flight 833 ms) |
| 3 | Rolling Meteor | `CleansingFireWall` 1–5 | P0 | tier-driven lines + Maven zap gaps |
| 4 | Flame Wall / Push | 12182 / 12183 | P1 | server-owned `flame_wall.ao` band, 37 pieces |
| 5 | Molten Minotaur | 3628 → 9550 | P1 | summoned on each Uber meteor phase; AI melee only |
| 6 | Searing Rune | Buff 2056 / 2063 | P0 | partial: three random circles + 10 s Cauterised Flesh |
| 7 | Default attack / Dash Slash | 422 / 10553 → 7372 | lower | basic melee and dash wired |

## Per-skill specification

### 2.1 Default attack — `MeleeAtAnimationSpeedFireUnique` (422, stat set 435)
75% physical→fire (`ConstantStats [1105]=[75]`). Uses the actor's melee clip (`AttackMs`). Melee reach from
`MonsterVarieties.MaximumAttackDistance`.

### 2.2 Dash Slash — `DTTCleansingBossDashSlash` (10553, 1333 ms) → `GACleansingBossDashSlash` (7372)
Cast 1333 ms, action `DashSlash` (slot 86); hit `GeometryAttack` 916. Teleports to the target cell and hits a
9-cell radius (LOW placeholder from the contact timing 0.65 s).

### 2.3 Annihilation (mortar barrage) — 8250 → 4563 (P0)
- 8250 `EASCleansingBossBugBarrage`: 4.0 s zero-damage stance; its clip fires `contact` 42 times from 1.500 s every
  50 ms (last 3.550 s). Each contact launches CleansingBossBugBomb projectiles (4563: 75% phys→fire, 20% ignite,
  15% fire pen, speed 750, flight clip 833 ms).
- 85/Uber row: `number_of_projectiles_override` 1 → 3, spread 30 → 40.
- Implementation: `FireBarrageContact` spawns one bomb per contact from the boss position, glides to a target cell
  in 833 ms, blast radius 5.5 cells (LOW). Known gap: spread is clamped 0–150°; bomb impact art shares `bug_impact`.

### 2.4 Incineration (Lantern) — 8251 → 7396 / 7397 (P0)
- Cast 6.0 s; `lantern_01` clip has a single `contact` at 5.112 s; `GeometryAttack` 916/926 `__col6` = 83 cells hit
  radius; centre rule `voll_slam_damage_+%_final_at_centre` = 300 (×4) over the inner third; unblockable on Uber.
- 7397 adds `base_skill_effect_duration = 10000` (10 s fire ground, radius 83, DPS placeholder 0.10 of hit max)
  and applies research Buff 2063 Cauterised Flesh (−5% max fire res, travel cooldown recovery −50%, 10 s).
- Normal 7396 does not apply the 10 s fire ground or Cauterised Flesh.
- Implementation anchors the explosion on `onActionStarted.startedAt + 5.112 s` so the blast matches the client clip.

### 2.5 Flame Wall / Push Flame Wall — 12182 / 12183 (P1)
- Tables: `SummonMovingFlameWall` 12182 clip `summon_flame_wall_01` 2500 ms (contact 1.423 s, CD 15 s);
  `PushMovingFlameWall` 12183 clip `push_flame_wall_01` 2000 ms (contact 1.161 s, zero damage).
- `.ot` anchors the wall at `end_face`: `GetLocation() + RotateLocation([0, -25])` = 25 cells ahead.
- Do not cast 12182: its client action builds unmanaged static wall nodes (only wire variants 3/4 move/delete
  them). The server plays 12183 for the windup and push, and draws the wall itself with 37 `flame_wall.ao`
  `PermanentServerEffect` pieces (spacing ~2.33 cells, band 84 cells = half-length 42, thickness ±3, LOW tuning).
- Push: glides the pieces with one `0x1ba MoveTo` each for `MoveSeconds` 3 s at 24 cells/s (LOW); contacts are
  checked along the swept band. Segments use a 30 s safety TTL and are removed explicitly at `EndAt`.

### 2.6 Rolling Meteor — `CleansingFireWall` 1–5 (P0)
- Five `GrantedEffects` 12177–12181, CastTime 2200 ms, CD 75 s, animation NULL; multiplier 4.0; public damage
  rows 7122–10683 fire. Tier selection is not established: the controller draws 1–3 (8/12/16 lines) normal and
  3–5 (16/17/18 lines) Uber to match the 8–16 / 16–18 range (LOW).
- Per tier stats drive `delay_between_spawns`, `repeat_count`, `number_of_projectiles_override` (20),
  `move_delay` (2000), `maven_projectiles_to_destroy` (6–10); 20 orbs per line, spacing 9, half span 95, speed 30
  cells/s (LOW placeholders).
- Lines are orthogonal (4 cardinal directions, never repeating the previous one). The Maven (visual stand-in)
  hovers at the arena centre, turns smoothly, and zaps `maven_projectiles_to_destroy` orbs per line with
  `CleansingBossMavenZap` beams at the 0.2 s zap ticks, leaving a gap.
- The arena rune uses the real `CleansingFireArenaRune` object type with StateMachine `active=1`
  (`arena_glow.ao`), broadcast to the whole area and tracked in `effects`.
- Orbs always ignite and bypass block/dodge/spell suppression (Wiki). 85 adds a Molten Minotaur at each phase and
  the 16–18 line range.

### 2.7 Molten Minotaur — `SSMUberExarchMinotaur` (3628) → `CleansingFodder2Uber` (9550) (P1)
- Uber only, one is added at each Rolling Meteor phase start on a living player (`SummonedSpecificMonsters` 610),
  persists until killed and dies with the Exarch.
- Variety 9550 grants 420/422 (melee physical / 75% fire), 7378 `GACleansingBossSlam`, 7385 `GACleansingBossSlamBigUber`.
- Three client loops (from `CleansingFodder2.act/.ao/.ot` + VaalCultistBeast `rig.amd`):
  - stance 1: `Melee = attack_01 then attack_02` (1666+1666 ms), two cones (`angle 2.3911 rad`, length 210 world
    units ~ 19.3 cells +2 padding), hits at 0.5243 s and 1.666+0.5359 = 2.2019 s; each swing uses the AI-chosen kit
    slot (420 physical / 422 75% fire, alternated);
  - `ChangeToStance2 = rage_01` (2333 ms, one-way): `slam` events at 1.70051 / 1.76746 s each land GE 7378 (radius 7);
    enrage trigger placeholder: after the first stance-1 combo (or 8 s after summon) with a living player within 18
    cells;
  - stance 2 (`movement_speed 800` vs 200, `Melee = rage_attack_01` 3133 ms): hits at 0.22162 (left cone), 0.41711
    (right cone) and 2.26701 s (third `slam` = GE 7385 SlamBigUber, radius 32, always hit / cannot be blocked,
    dodged or suppressed); movement speed x4; `SetMonsterStanceAsync(..., 1)` (Actor byte 1 = stance2); kit
    `Seconds` changed to 3.133. The client `.ot` plays the burn decal on `on_event_slam_for_rage_attack_01`.
- Wiring: `OwnsMinotaurContact` (registered in `GameModule` via `MonsterKitHooks.AddContactOwner`) makes the native
  420/422 contacts a no-op (both ordered and lockstep walk-up paths); `StepMinotaurs` lands every cone/slam hit from
  the `.ao` times and shapes, scaled by the `BusyUntil` span. `rage_01` slam positions use the minotaur's cell
  (model-space fist offsets not mapped), cone Left/Right offsets are not modelled, the 7385 `-15% fire res` and
  `InterruptSkillEventType` are not wired.

### 2.8 Searing Rune — Buff 2056 / 2063
- Wiki: "Tiled rune patterns move across the arena…" — Searing Rune (Fire Damage over time, prevents Life/ES
  recovery, while standing) and Cauterised Flesh (−5% max fire res, travel skills 50% reduced cooldown recovery
  speed, persists 10 s after leaving).
- Buff stats (`CDB`): 2056 stats 2022 `base_fire_damage_taken_per_minute`, 1936 `cannot_recover_life`, 7958
  `no_energy_shield_recovery`; 2063 stats 944 `base_maximum_fire_damage_resistance_%`, 16248
  `travel_skill_cooldown_speed_+%_final_from_fire_rune` (also referenced by Uber lantern `GeometryAttack` 926 with
  values [-50,-50]).
- No GrantedEffect among the boss's 16 maps to the rune (achievement 376 `…WithSearingRune`); the rune is a
  server-scripted ground hazard reusing `CleansingFireCell` / `UberMapExarchDaemon` (10308). The T17 map hazard
  `MapSearingRunes` (`Stat.MapExarchTraps` → 10308 ambush) shares `UpdateRune`.
- Client asset: `Metadata/Monsters/CleansingFireCell/CleansingFireCell.ao` (10308's AO) uses the
  `snake_rune/rig.amd` clips 0 `idle_off`, 1 `idle_on` (loop 1250 ms), 2 `off`, 3 `on`; `EffectObject` requires an
  explicit `AnimationId` to draw (1 idle loop, 3 one-shot ignition). Current `RuneScale = 0.42` (live visual
  calibration; 1.0 filled the screen, 0.1 was tiny), `RuneSquareHalfCells = 2.45` (square damage region, forum
  3818910). `rune_fx.sm` bounds ±266.8 AO units; the visible sigil is about 1/4 of the mesh.
- Current code: `UpdateRune` applies 2056 while standing, extends 2063 to 10 s with `Math.Max` (never truncating a
  longer lantern debuff) and clears 2063 after leaving; 0.5 s Fire DoT ticks at 0.43 × flame-wall max damage ×
  `min(overlap, 4)` (LOW placeholder); stats come from `AtlasBosses.PlayerStats` reading `SearingRuneUntil`
  (−5% max fire res, −50% travel cooldown speed).
- Distribution: a single **static sparse rectangle** of independent sigils stamped once on the floor (no movement,
  no chasing snake): 4×6 = 24 tiles normal / 4×8 = 32 tiles Uber, pitch 10 cells; unlock: 85 from the start, 84 at
  50% boss life lost; frozen in phases (no new spawns / no movement). Logs `SearingRune rectangle spawned …`.
  Gaps inside/beyond the rectangle are not procedurally filled; the community descriptions of a moving
  "snake" (6/16 tiles, 30/80 tiles) remain unconfirmed by client tables and are LOW.

## Passive / phase framework

- Identity: `CleansingBoss` 9588 (normal) / 9589 (Gauntlet); Uber uses area level 85 or item row 4185
  (`IsUberExarchFight`). `MapDeviceRecipes` 60 = four Blazing Fragments (`[4185,4185,4185,4185]`).
- Phase gate: default `LifePhases [75, 50, 25]`; the meteor intermission runs while the gate is active and ends when
  the orbs are gone (`EndIntermission`). A meteor phase clears in-flight pre-intermission attacks and bumps the cast
  epoch so late `actionStarted` callbacks cannot re-arm state.
- Wipe/abort/cleanup: `OnIntermissionAborted` and `OnCleanup` cancel owned actions, bump `ActionGeneration`, clear
  pending attacks/walls/bombs/beams and remove the arena rune (tracked in `effects`, retired on `Stop`).

## Modified files

- `Modules/Core/Game/Monster/EldritchBossFights.cs` — `SearingExarchFight` implementation (including the Molten
  Minotaur three-loop script and the Searing Rune ground hazard).
- `Modules/Core/Game/Monster/CampaignBossHelpers.cs` — `SpawnTimedEffect` optional `animationId` (T17 rune AAO).
- `Modules/Core/Game/World/MapSearingRunes.cs` — shared rune constants and square tile test.
- `Modules/Core/Game/GameModule.cs` — `MonsterKitHooks.AddContactOwner(SearingExarchFight.OwnsMinotaurContact)`.
- `Modules/Core/Game/Monster/AtlasBossFight.cs` — `Effect()` optional animation id / height (`float.IsFinite`,
  `BlobWriter.FixedHeight`), `RemoveEffect` destroys awake effects via `SendWorldDestroy`.
- `Modules/Core/Game/Monster/AtlasBosses.cs` — Exarch damage interpolation and per-level stat row selection
  (`IsSearingExarch` in `Attack`'s `MonsterEffectLevel`), buff rows 2056/2063, player stats.
- `Modules/Core/Game/Monster/Monsters.cs` — walk-up contact-ownership hook consent.
- `Agents/status/monsters.md`, `Agents/roadmap/monsters.md` — status/roadmap lines.

## Explicitly not done (insufficient evidence)

- No invented values for the Searing Rune tile pattern, DoT, or unlock schedule; no client-side AI script exists.
- No extra `.ot` state-machine or animation slots beyond what the extracted client files show.
- No change to the unverified phase thresholds or damage tuning beyond read-in-build rows.

## Verification plan

1. `dotnet build GameServer.slnx` (0 warnings, 0 errors) and Data/Core/Gateway test suites.
2. Live level 85 Uber with the real client: check Incineration timing/radius/10 s fire ground, barrage
   contacts/bombs, meteor tiers/gaps/Maven zap, flame wall pieces/push/expiry, minotaur summon/despawn/melee,
   Searing Rune 2056/2063 timers, and co-op second viewer for broadcasts/cleanup.
3. Live level 84 regression (7396-only lantern, no minotaur, no Uber fire ground/Cauterised Flesh).
4. Other Atlas bosses touched by the global `RemoveEffect` change (Shaper/Elder/Maven etc.) smoke check.

## Evidence index

- `notes/A-data-tables.md` — resolved client table rows per skill.
- `notes/B-animation-effects.md` — `.act`/`.ao`/`.ot` excerpts and VFX asset tree.
- `notes/C-clips-and-timing.md` — clip lengths, contacts, animation slots.
- `notes/D-wiki.md` — public wiki/community sources and conflicts.
- `notes/E-code-actions.md` — client action/function notes.
- `notes/F-video-frames.md` — video frame observations and version differences.

## Progress

- 2026-12-22: Incineration (damage/timing/radius), flame wall, barrage and meteor phase implemented; PR #2562 opened.
- 2026-12-23: Molten Minotaur three-loop combo/enrage/stance 2 implemented via contact ownership; Searing Rune
  reworked to the CleansingFireCell AO with an explicit AnimationId and a static sparse rectangle (4×6/4×8, 10-cell
  pitch, square 4.9-cell hazard, 10 s Cauterised Flesh, overlap stacks up to 4).
- 2026-12-24: review blockers addressed: co-op broadcast/tracking for arena rune and beams, cast-epoch guards and
  intermission cleanup of pre-intermission attacks, rune Cauterised Flesh no longer truncated, Exarch per-level
  stat rows for level 84, finite-height guard, zap-loop guards, spread clamp, avatar-segment safety TTL, removed
  raw client dumps and temporary extraction scripts, docs-scan links sanitised.
