# The Searing Exarch — mechanics, fight flow, skills, animation and VFX

Research report for the 3.29.3c client (build 327984). Evidence classes: **read-in-build** (row or file string),
**derived** (arithmetic on read-in-build data), **inferred** (reasoned link), **not-established**, **LOW**
(placeholder awaiting live calibration). Detailed tables are in `notes/A`–`notes/E`; video observations in
`notes/F`; per-skill implementation notes in `REPAIR.md`.

## 1. Identity and entry

- The Searing Exarch is the `CleansingBoss` monster variety 9588 (normal) / 9589 (Gauntlet) in area
  `Absence of Patience and Wisdom` (`MapWorldsPrimordialBoss3`).
- Entered with an **Incandescent Invitation** in the Map Device (quest version first, then tradeable drops every
  28 T14+ Searing-Exarch-influenced maps). Uber uses four Blazing Fragments (`MapDeviceRecipes` row 60:
  `[4185,4185,4185,4185]`), area level 85, item row 4185.
- Not to be confused with the Eater of Worlds (separate blue boss) or the Maven (the purple-beam helper in the
  Rolling Meteor phase; `CleansingBossMavenZap`, `maven_projectiles_to_destroy`).

## 2. Arena and difficulty variants

- Normal level 84 and Uber level 85 share the same arena map; Uber is not a separate arena.
- Uber changes (Wiki + `client.db`): area mod "Monsters take 70% less damage"; Mortar fires 2 extra projectiles
  per shot (3 instead of 1); each Rolling Meteor phase summons a Molten Minotaur that persists until killed;
  Rolling Meteor lines 16–18 instead of 8–16; lantern 7397 adds the 10 s fire ground and Cauterised Flesh.
- The fight is not health-locked between phases; dropping from 100% straight to 20% can chain multiple phase
  transitions (community observation; phase gate `LifePhases [75, 50, 25]`).

## 3. Stat sheet and damage

- `MonsterVarieties` 9588: MonsterTypesKey 3114, movement speed 37, attack range 4–20, granted effects
  `[422, 8250, 8251, 10553, 12177, 12182, 12183, 4563, 7396, 7372, 12178, 12179, 12180, 12181, 3628, 7397]`.
- Resolved damage rows come from `GrantedEffectStatSets` / `GeometryAttack` via `AtlasBosses.Attack`; the Exarch's
  elemental skills carry FloatStats whose values are interpolated at the actor level. `MonsterEffectLevel` selects
  the per-difficulty row (7396 req 84, 7397 req 85) so level 84 uses the normal row.
- Player debuff rows: Buff 2056 (Searing Rune: `base_fire_damage_taken_per_minute`, `cannot_recover_life`,
  `no_energy_shield_recovery`) and Buff 2063 (Cauterised Flesh: `base_maximum_fire_damage_resistance_%`,
  `travel_skill_cooldown_speed_+%_final_from_fire_rune`).
- Only documented immunity: phase-scoped immunity during "Fires of a Thousand Suns" (3.17.1 note).

## 4. Skill table (16 granted effects)

| Effect | Internal name | Role |
|---|---|---|
| 422 | `MeleeAtAnimationSpeedFireUnique` | default attack (75% phys→fire) |
| 8250 | `EASCleansingBossBugBarrage` | Annihilation cast stance (4 s, 42 contacts) |
| 4563 | `MMSCleansingBossBugBarrage` | Annihilation projectile (3 on Uber, 75% fire) |
| 8251 | `EASCleansingBossMurderLantern` | Incineration cast (6 s) |
| 7396 | `GSCleansingBossLanternExplosion` | Incineration explosion (normal) |
| 7397 | `GSCleansingBossLanternExplosionUber` | Incineration explosion + 10 s fire ground + 2063 |
| 12182 | `SummonMovingFlameWall` | Flame Wall ("Disintegration!") — not cast by server |
| 12183 | `PushMovingFlameWall` | Push Flame Wall ("Cleansing!") |
| 10553 | `DTTCleansingBossDashSlash` | Dash Slash cast (1333 ms) |
| 7372 | `GACleansingBossDashSlash` | Dash Slash hit |
| 12177–12181 | `CleansingFireWall` 1–5 | Rolling Meteor lines |
| 3628 | `SSMUberExarchMinotaur` | Uber minion summon (CleansingFodder2Uber 9550) |
| 12177 | `CleansingFireWall` | also used as the generic fire-wall effect |

Voice lines from `NPCTextAudio`: "Annihilation!" (`CleansingFireFirebug*`), "Incineration!"
(`CleansingFireLantern*`), "Cleansing!" (`CleansingFirePush*`), "Disintegration!" (`CleansingFireExtraA*`),
"The fires of a thousand suns!" (`CleansingFireEpicMagic*`).

## 5. Fight flow

1. The boss enters with stance 2 (`ChangeToStance1`), then uses the rotation in `Act`: melee, Flame Wall windup
   (12183 clip), Annihilation barrage, Incineration lantern, Searing Rune placement, Dash Slash, chase.
2. At each life threshold (`LifePhases`) the intermission begins: shield on, boss hidden, Maven stand-in spawns at
   the arena centre, the arena rune glows, Rolling Meteor lines spawn at tier-defined intervals and the Maven zaps
   gaps; Uber also summons one Molten Minotaur at phase start.
3. When the orbs are gone the shield drops, the boss reappears at the centre and the rotation resumes with 3 s
   cooldowns. On wipe/abort/cleanup all temporary objects and in-flight casts are cleared.

## 6. Per-skill details

See `REPAIR.md` §2 for the full specification. Summary:

- **Annihilation**: 4.0 s cast, contacts from 1.500 s every 50 ms ×42, bombs 833 ms flight, blast 5.5 cells (LOW),
  Uber fires 3 bombs per contact spread 40°, 15% fire pen, 20% ignite.
- **Incineration**: 6.0 s cast, contact 5.112 s, radius 83 cells, ×4 damage inside the inner third, unblockable on
  Uber; 7397 leaves a 10 s fire ground (radius 83, DPS 10% placeholder) and applies Cauterised Flesh 10 s.
- **Flame Wall / Push**: windup 12183 clip (contact 1.161 s), wall anchored 25 cells ahead of facing, 37
  `flame_wall.ao` pieces across 84 cells, pushed 3 s at 24 cells/s (LOW), pieces removed at EndAt.
- **Rolling Meteor**: 20 orbs per line, 4 cardinal directions, tier stats for delay/repeat/move delay, Maven zaps
  6–10 orbs per line leaving gaps, orbs always ignite and bypass block/dodge/suppression.
- **Molten Minotaur**: Uber only, one per meteor phase, persists until killed; native contact suppressed and the
  `.ao` hit times landed by `StepMinotaurs` (see REPAIR §2.7).
- **Searing Rune**: Buff 2056 while standing (Fire DoT, no Life/ES recovery), Buff 2063 for 10 s after leaving
  (−5% max fire res, travel cooldown recovery −50%). No granted effect; server-scripted ground hazard using
  `CleansingFireCell` / `UberMapExarchDaemon` (10308); T17 `MapSearingRunes` shares `UpdateRune`.
- **Dash Slash**: 1333 ms cast, teleport to target and hit 9-cell radius (LOW).

## 7. Animation and VFX

- `CleansingBoss.act` (4744 B) defines the action pool and `stance2` intro; `CleansingBoss.ao` (70,622 B) is the
  boss VFX/animation controller; `CleansingBoss.ot` (7766 B) holds the state machine (`stance2` attached intro
  effect, `on_effect_event_end_face_for_SummonMovingFlameWall`, etc.).
- Effect tree under `.../CleansingFire/ao/`: `flame_wall.ao`, `lantern_explode.ao`, `bug_proj_01..10.ao`,
  `bug_impact.ao`, `maven_orb*.ao`, `arena_glow.ao`, `teleport.ao`, `snake_rune.ao`, etc.
- `flame_wall.ao` rig clips (0-based): 0 `end`, 1 `loop` (500 ms), 2 `start`; an `EffectObject` needs
  `AnimationId=1` to draw and loop. `maven_orb.ao` uses `orb_projectile` rig 0 end, 1 idle (2000 ms), 2 impact.
- The arena glow uses the real `CleansingFireArenaRune` object type with StateMachine `active=1` (not a bare
  PermanentServerEffect) because `arena_glow.ao` is a skinned `.amd` animation.
- The Maven stand-in uses `TheCollector.ao` with clips 11 (flying idle) and 13 (cast, 2500 ms), hovering above the
  arena centre; her beams are `MiscBeams` row 505 from palm bones.

## 8. Code architecture

- `SearingExarchFight` (`EldritchBossFights.cs`) derives from `AtlasBossFight`: `Act` rotation, `Ticks` timed
  effects, `Intermission` meteor phase, `OnIntermissionAborted` / `OnCleanup` teardown.
- Casts go through `SwingWith` → `ExecutorFor(area)` → `MonsterSwingCore`; the controller anchors timed parts on
  `onActionStarted.startedAt` and guards callbacks with a cast epoch so late callbacks cannot re-arm state after
  abort/cleanup.
- Objects are created via `Effect`/`SendWorldCreate` broadcast to `Present()` and tracked in `effects` so
  `RemoveEffect`, `Expire` and `Stop()` (RetireObjects) cover co-op and forced stops.
- `AtlasBossFight.RemoveEffect` destroys awake server effects with `SendWorldDestroy` (0x01a8 + 0x02bd pair);
  `Effect` accepts an optional `AnimationId` and a finite fixed height.
- The client has no AI script for the boss; the rotation, timings and geometry are server-side.

## 9. Conflicts and open items

- Searing Rune: tile pattern/count/speed, DoT value and unlock timing are not in client tables; community
  descriptions differ by version (6 vs 16 tiles, 30 vs 80 tiles, 1–5 snakes). Current implementation is a LOW
  approximation.
- Rolling Meteor: tier selection, exact line count mapping and orb radius/spacing/speed are LOW placeholders.
- Flame Wall band size/speed and the 25-cell anchor distance are tuned placeholders.
- Dash Slash contact geometry and timing need live confirmation.
- Molten Minotaur enrage trigger and cone left/right offsets are placeholders (no `.ais`).
- Community claims not corroborated by tables: "20% health triggers the sun phase", 5 fragments (correct is 4).

## 10. Next steps

- Live calibration of the LOW parameters above on level 85, then level 84 regression and co-op checks.
- Add automated checks only if the maintainers allow local tests (not committed).
- Update status/roadmap lines when tuning lands.

## 11. Evidence index

- `notes/A-data-tables.md` — resolved tables per skill.
- `notes/B-animation-effects.md` — `.act`/`.ao`/`.ot` excerpts and VFX assets.
- `notes/C-clips-and-timing.md` — clip timings and contacts.
- `notes/D-wiki.md` — wiki/community sources and conflicts.
- `notes/E-code-actions.md` — client action code notes.
- `notes/F-video-frames.md` — video frame evidence (2022–2026).
- `data/exarch-actions.json`, `data/exarch-granted-effects-chain.json` — derived summaries (no raw dumps).
