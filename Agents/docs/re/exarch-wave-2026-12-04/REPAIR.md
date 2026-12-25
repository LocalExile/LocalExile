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
- Uber only, one per Rolling Meteor phase start on a living player (`SummonedSpecificMonsters` 610), persists
  until killed and dies with the Exarch.
- Variety 9550 grants 420/422 (melee physical / 75% fire), 7378 `GACleansingBossSlam`, 7385 `GACleansingBossSlamBigUber`.
- Implementation: `SummonMinotaur` spawns the variety with the two melee kit slots; AI chases and starts swings.
  `OwnsMinotaurContact` makes the native contact a no-op and `StepMinotaurs` lands the cone/slam hits from the
  `.ao` timings (`attack_01` 0.524 s, `attack_02` 2.202 s; enrage `ChangeToStance2` `rage_01` slams at 1.7005 /
  1.7675 s; stance 2 `rage_attack_01` swipes 0.222 / 0.417 s and big slam 2.267 s). Enrage trigger and cone
  left/right offsets are placeholders (no `.ais` ships).

### 2.8 Searing Rune — Buff 2056 / 2063
- Wiki: "Tiled rune patterns move across the arena…" — Searing Rune (Fire Damage over time, prevents Life/ES
  recovery, while standing) and Cauterised Flesh (−5% max fire res, travel skills 50% reduced cooldown recovery
  speed, persists 10 s after leaving).
- Buff stats (`CDB`): 2056 stats 2022 `base_fire_damage_taken_per_minute`, 1936 `cannot_recover_life`, 7958
  `no_energy_shield_recovery`; 2063 stats 944 `base_maximum_fire_damage_resistance_%`, 16248
  `travel_skill_cooldown_speed_+%_final_from_fire_rune` (also referenced by Uber lantern `GeometryAttack` 926
  with values [-50,-50]).
- No GrantedEffect among the boss's 16 maps to the rune (achievement 376 `…WithSearingRune`); the rune is a
  server-scripted ground hazard reusing `CleansingFireCell` / `UberMapExarchDaemon` (10308). The T17 map hazard
  `MapSearingRunes` (`Stat.MapExarchTraps` → 10308 ambush) shares `UpdateRune`.
- Current code (2026-12-22 PR scope): `Act` places 3 random `snake_rune.ao` circles around the target every 12 s
  (max 8, 14 s); `InsideRune` radius 6; `UpdateRune` applies 2056 while inside, 2063 extended to 10 s
  (`Math.Max` so it never truncates a longer lantern debuff) and clears it after leaving; 0.5 s Fire DoT ticks at
  0.43 × flame-wall max damage (LOW placeholder); stats come from `AtlasBosses.PlayerStats` reading
  `SearingRuneUntil` (−5% max fire res, −50% travel cooldown speed).
- Known gaps: tile geometry/pattern, unlock timing and count, DoT value are not established in client data; the
  current three-circle approximation and 12 s cadence are LOW.

### 2.9 Teleport
The boss teleports back to the arena centre after the meteor phase (`boss.Walk.Teleport`, hidden until phase end).

## Passive / phase framework

- Identity: `CleansingBoss` 9588 (normal) / 9589 (Gauntlet); Uber uses area level 85 or item row 4185
  (`IsUberExarchFight`). `MapDeviceRecipes` 60 = four Blazing Fragments (`[4185,4185,4185,4185]`).
- Phase gate: default `LifePhases [75, 50, 25]`; the meteor intermission runs while the gate is active and ends when
  the orbs are gone (`EndIntermission`). A meteor phase clears in-flight pre-intermission attacks and bumps the cast
  epoch so late `actionStarted` callbacks cannot re-arm state.
- Wipe/abort/cleanup: `OnIntermissionAborted` and `OnCleanup` cancel owned actions, bump `ActionGeneration`, clear
  pending attacks/walls/bombs/beams and remove the arena rune (tracked in `effects`, retired on `Stop`).

## Modified files

- `Modules/Core/Game/Monster/EldritchBossFights.cs` — `SearingExarchFight` implementation.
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
- 2026-12-24: review blockers addressed: co-op broadcast/tracking for arena rune and beams, cast-epoch guards and
  intermission cleanup of pre-intermission attacks, rune Cauterised Flesh no longer truncated, Exarch per-level
  stat rows for level 84, finite-height guard, zap-loop guards, spread clamp, avatar-segment safety TTL, removed
  raw client dumps and temporary extraction scripts, docs-scan links sanitised.
