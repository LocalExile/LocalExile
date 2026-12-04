# Session state

Updated: 2026-12-04 (stage 3 delivered; stage 4 next)
Branch: `refactor/actor-runtime-stage-1`; code head `f32433cf6`, docs commit follows
Local base commit: `18ec3c584` (planning docs head)
Active stage: 4 - Act 6-10 static encounter batches (recon next)
Stage status: stages 1-3 delivered; stage 4 planned

## Goal of this stage

Stage 4: split each static `*Encounter` into a per-viewer `Bind` and one `Step` per area frame,
then move the Act 6-10 families in batches behind the host.

(Stage 3, delivered: one `AtlasBossFight` step per area frame, every viewer bound, no per-fight
`Gate`, executor-owned swings, all 15 subclasses unchanged. Stage 2: per-fight Gruthkul phase
model. Stage 1: the area encounter host.)

## Research absorbed

Stage 3 (delivered):
- Parallel Change -> host and old `AreaTick` never live together; the registration was removed.
- Update Method -> bind every viewer, then one step per area frame.
- Keep async methods alive / Task exception -> `SwingWith` is executor-owned; no `_ = Run`.
- Single Writer -> the host/executor owns the fight; `Gate` deleted.

Stage 4 rows to read before implementation: Branch by Abstraction, Legacy Seam, Characterization
Testing, State, Update Method. The static families keep their authored `Fight.Step`; only the bind
and step ownership moves.

## Done

- Stage 1 delivered: `410960d81` host, `1c4c8ae05` Gruthkul migration, `55d1e6efd` guard test,
  `f8d3c666c` docs. Solo, co-op, hot reload, suites.
- Stage 2 delivered: `e3fc6e498` phases, `1cc4e193f` per-fight model, `8d1f47d76` test,
  `81f28b9d5` docs. Live enrage at 50% and saved phase after hot reload.
- Stage 3 delivered: `a10bf5e26` bind all viewers, `d5c3c3aa7` remove gate, `baa5eddb9` executor
  swings, `974c2bb1d` creator bar, `f32433cf6` one viewer entry/stop area, `6f8a2f5e0` docs.
  Solo Shaper/Elder/Sirus/Maven, co-op bind path in a party instance, hot reload.

## In progress

- Stage 4 reconnaissance is next. No code changes for it yet.

## Blocked

- Nothing.

## Next exact action

- Read `04-static-encounter-batches.md` and its Research notes, then run the `explore` recon on
  `Act6To8Encounters`/`Act9To10Encounters`, one representative `*Encounter` and its ABI/host seam.

## Evidence

- stage 3: full Gateway 1465 passed / 1 skipped / 0 failed; Shaper `started=14 completed=14
  invariant=ok`; co-op both viewers bound; hot reload resets the fight; Sirus static path recorded.
- stage 2: focused 35/35; Gateway 1464/1465; enrage at 50%; saved phase restored.
- stage 1: Data 47/47, Core 568/568, AI 133/133, Gateway 1463/1464; solo + co-op + trace + reload.
- rollback stage 3: `f32433cf6`, `974c2bb1d`, `baa5eddb9`, `d5c3c3aa7`, `a10bf5e26`
- rollback stage 2: `1cc4e193f` then `e3fc6e498`
- rollback stage 1: `1c4c8ae05` then `410960d81`

## Subagent log

- explore/architect/reviewer per stage; stage 3 review found the creator appended twice, fixed and
  re-tested. Stage 3 live co-op required the normal client (headless `/invite` does not form a
  party); private arenas do not accept party travel, so the bind path was checked in `2_7_9`.

## Open questions

- Spawned/aggro boss bar can be sent twice on the spawn frame (AI pass + `Bind`), pre-existing and
  idempotent. Recorded in stage 3; monitor in stage 6.
- "Boss runs in place": movement code untouched; `CastAction` orders a zero-length walk at the
  boss's cell for casts. Reproduce on base with the same area/seed before calling it a regression.
