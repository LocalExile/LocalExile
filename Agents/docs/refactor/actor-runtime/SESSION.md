# Session state

Updated: 2026-12-04 (stage 3 delivered; stage 4 next)
Branch: `refactor/actor-runtime-stage-1`; code head `f32433cf6`, docs commit follows
Local base commit: `18ec3c584` (planning docs head)
Active stage: 4 - Act 6-10 static encounter batches (recon next)
Stage status: stages 1-3 delivered; stage 4 planned

## Goal of this stage

Stage 4: move the static `*Encounter` fights from per-player `AreaTick` to the area host in family
batches, splitting each class into **Bind(viewer)** (bar, markers, per-player setup) and
**Step(runner)** (phases, adds, hazards, damage), with one simulation owner per fight.

## Research absorbed

- Branch by Abstraction / Legacy Seam -> the host binding table is the seam; each family moves
  behind it, then its `AreaTick` row is deleted -> `AreaEncounterHost.cs`, the two registries.
- Characterization Testing -> capture each class's current `Tick`/`Step` behavior before the split;
  the parity contract per class and the live log lines are that record -> stage doc, per-class commit.
- State -> per-player markers and first-initialization sends belong to `Bind`; phase/add/hazard
  simulation stays in `Step` -> each `*Encounter`.
- Update Method -> one `Step` per fight per area frame, after the ordinary AI start; packet order is
  part of the contract.
- Parallel Change -> keep the old `AreaTick`/`Gate` until the batch's solo+co-op check, then remove
  the row and gate in a separate commit.
- Stage 4 conflict to watch: `BossBars`/`Scenes` are area-wide sets while the bar is sent per player;
  the bind split must not assume "once per area" means "once per viewer".

## Research absorbed

Stage 4 (this stage):
- Branch by Abstraction / Legacy Seam -> the host binding table is the seam; each family moves
  behind it, then its `AreaTick` row is deleted -> `AreaEncounterHost.cs`, the two registries.
- Characterization Testing -> capture each class's current `Tick`/`Step` behavior before the split;
  the parity contract per class and the live log lines are that record -> stage doc, per-class commit.
- State -> per-player markers and first-initialization sends belong to `Bind`; phase/add/hazard
  simulation stays in `Step` -> each `*Encounter`.
- Update Method -> one `Step` per fight per area frame, after the ordinary AI start; packet order is
  part of the contract.
- Parallel Change -> keep the old `AreaTick`/`Gate` until the batch's solo+co-op check, then remove
  the row and gate in a separate commit.
- Conflict to watch: `BossBars`/`Scenes` are area-wide sets while the bar is sent per player; the
  bind split must not assume "once per area" means "once per viewer".
- Primary sources read in full on 2026-12-04: Branch by Abstraction, Legacy Seam, Characterization
  Testing, Update Method, State. Applied limits: the abstraction is temporary (delete the old
  `AreaTick` row after parity); a seam must not require editing every boss; characterization records
  current behavior including bugs; update order and list mutation are significant; markers are not
  phase state.

Earlier stages: Legacy Seam/Branch by Abstraction/Update Method/Keep async/TAP/Single Writer
(stage 1), State/Game AI Pro/Siu/Characterization (stage 2), Parallel Change/Update Method/
Keep async/Task exception/Single Writer (stage 3).

## Done

- Stage 1 delivered: `410960d81` host, `1c4c8ae05` Gruthkul migration, `55d1e6efd` guard test,
  `f8d3c666c` docs. Solo, co-op, hot reload, suites.
- Stage 2 delivered: `e3fc6e498` phases, `1cc4e193f` per-fight model, `8d1f47d76` test,
  `81f28b9d5` docs. Live enrage at 50% and saved phase after hot reload.
- Stage 3 delivered: `a10bf5e26` bind all viewers, `d5c3c3aa7` remove gate, `baa5eddb9` executor
  swings, `974c2bb1d` creator bar, `f32433cf6` one viewer entry/stop area, `6f8a2f5e0` docs.
  Solo Shaper/Elder/Sirus/Maven, co-op bind path in a party instance, hot reload.

## In progress

- Stage 4 Batch A code + solo live done (Ryslatha, Abberath, Tukohama, Shavronne). Co-op for
  Abberath's per-viewer gates and the batch-end gate/Tick removal are pending.

## Blocked

- Batch A co-op: the two clients did not form a party in the last run, so the second client created
  its own instance. Needs a real party (or a bridge accept) before the batch can close.

## Next exact action

- Re-run the Abberath co-op check with a formed party; then remove the four `Gate`/old `Tick`
  rollback lines in one batch commit.

## Evidence

- stage 4 Batch A solo: one controller per fight; Ryslatha `Parasite Spit`, Abberath
  `Meteor Upheaval` + markers, Tukohama `Sunder`, Shavronne `Lightning Pulse`/`Summon Tome`.
- stage 4 automated: full Gateway 1466 passed / 1 skipped / 0 failed; focused 25/25.
- stage 3: full Gateway 1465/1466; Shaper/Elder/Sirus/Maven solo, co-op bind path, hot reload.
- stage 2: focused 35/35; Gateway 1464/1465; enrage at 50%; saved phase restored.
- stage 1: Data 47/47, Core 568/568, AI 133/133, Gateway 1463/1464; solo + co-op + trace + reload.
- rollback stage 4: revert the class commit to restore its `AreaTick` row; the table is independent.
- rollback stage 3: `f32433cf6`, `974c2bb1d`, `baa5eddb9`, `d5c3c3aa7`, `a10bf5e26`.
- rollback stage 2: `1cc4e193f` then `e3fc6e498`.
- rollback stage 1: `1c4c8ae05` then `410960d81`.

## Subagent log

- explore/architect/reviewer per stage; stage 3 review found the creator appended twice, fixed and
  re-tested. Stage 3 live co-op required the normal client (headless `/invite` does not form a
  party); private arenas do not accept party travel, so the bind path was checked in `2_7_9`.

## Open questions

- Stage 4 recon: registries are `Act6To8Encounters.cs:80-147` / `Act9To10Encounters.cs:53-106`;
  Abberath already does per-player `SyncGatesForPlayer` + `BindSceneMarkers` before the runner check;
  `Act6To8SideBossPolish` has 6 areas; Gruthkul has no `Gate`/`AreaTick`; no binding-table test exists.
- Corrected earlier note: `ShowBossLifeBar` goes through `SendWorldRecord` -> `AreaDelta`, which
  broadcasts a shared monster's state to every viewer (`Program.WorldOutput.cs:118-131`). The late
  joiner does not need a second `ShowBossLifeBar` call; `BossBars`/`Scenes` being per area is the
  broadcast design, not a missing-bar bug. `Bind` must therefore not re-send the bar per viewer.
- "Boss runs in place": movement code untouched; `CastAction` orders a zero-length walk at the
  boss's cell for casts. Reproduce on base with the same area/seed before calling it a regression.
