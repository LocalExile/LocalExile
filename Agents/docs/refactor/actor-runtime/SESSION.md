# Session state

Updated: 2026-12-04 (stage 2 delivered; stage 3 next)
Branch: `refactor/actor-runtime-stage-1`; code head `8d1f47d76`, docs commit follows
Local base commit: `18ec3c584` (planning docs head)
Active stage: 3 - Atlas boss host (recon next)
Stage status: stages 1 and 2 delivered; stage 3 planned

## Goal of this stage

Stage 3: one `AtlasBossFight` step per area frame, every viewer bound before it, no per-fight
`Gate`, executor-owned swings, all 15 subclasses unchanged.

(Stage 2, delivered: each Gruthkul fight owns its phase controller and timeline through
`BossEncounter`; `LifePhaseGate` stayed the transition authority.)

## Research absorbed

Stage 2 (delivered):
- State -> the two-phase authored FSM stays; the model is per fight, not a global singleton ->
  `GruthkulEncounter.GruthkulPhases`.
- Game AI Pro / Siu et al. -> keep authored behavior and separate phase state from encounter
  direction; no event execution, no rotation rewrite -> `Fight`, `GruthkulTimeline`.
- Characterization Testing -> one test records per-fight independence and the 50% threshold rather
  than asserting a new behavior -> `GruthkulEncounterModelTests`.
- Conflict: "call `Timeline.Due` every Step" from the stage doc was rejected after review: `Due`
  allocates and blanks `Next`; the debug snapshot reads the registered timeline, and no event
  executes in this stage. Recorded as a deliberate deviation.
- Stage 1 (delivered) absorbed Legacy Seam, Branch by Abstraction, Update Method, Keep async methods
  alive/TAP and Single Writer; details remain in `01-area-controller-host.md`.
- Stage 3 research rows will be read before its implementation: Parallel Change, Update Method,
  Keep async methods alive, Task exception handling, Single Writer.

## Done

- Stage 1 delivered: `410960d81` host, `1c4c8ae05` Gruthkul migration, `55d1e6efd` guard test,
  `f8d3c666c` docs. Solo, co-op, hot reload and all suites recorded.
- Stage 2 recon: `BossEncounter` is `internal` with default lifecycle hooks; `Bind` registers per
  monster; `CanAdvance` is pure; `Due`/`Next` allocate; no `StartedAt` field; no Gruthkul
  controller row.
- Stage 2 design review: GO-WITH-CHANGES (no `Due`, bind in the initialized block, no duplicate
  `StartedAt` for debug, internal nested factories, one ownership test).
- `e3fc6e498` extract phase definitions.
- `1cc4e193f` own the model per fight (`Fight : BossEncounter`, `Bind`, `startedAt`, `Phases`).
- `8d1f47d76` characterize the phase model.
- Stage 2 live: enrage once at 50%, hot reload restores `controller active (enraged=True)` with no
  second `sub-50`; evidence in `02-shared-encounter-model.md`.
- Stage 3 commits: `a10bf5e26` bind all viewers, `d5c3c3aa7` remove gate, `baa5eddb9` executor
  swings, `974c2bb1d` creator bar.

## In progress

- Stage 3 code landed and solo live recorded (Shaper + Sirus, executor invariant `ok`). Remaining:
  co-op with the real client and hot reload mid-fight.

## Blocked

- Co-op only: the headless client does not form a party (`/invite` produces no notice), so the
  second client creates its own instance. Needs the real client.

## Next exact action

- Real-client co-op: A in the Shaper/Elder fight, B joins the same instance, both get the bar and
  effects, no duplicate casts; then a module reload mid-fight.

## Evidence

- stage 3 automated: full Gateway 1465 passed / 1 skipped / 0 failed; focused Atlas/model/host 21/21
- stage 3 live Shaper: one `fight started`, kit `0x4000`-`0x4004`, executor
  `started=14 completed=14 ... invariant=ok`, `host` increments
- stage 3 live Sirus: static `[Sirus] laboratory arrival`/native skills; Atlas scan creates no
  fight (`started=0`), `SirusFight` only for Gauntlet/Standalone/Mirage
- stage 2 live: enrage once at 50%; hot reload restores `enraged=True` with no second `sub-50`
- stage 2 automated: focused 35/35; Gateway 1464 passed / 1 skipped / 0 failed
- rollback stage 3: revert `f32433cf6`, `974c2bb1d`, `baa5eddb9`, `d5c3c3aa7`, `a10bf5e26`
- rollback stage 2: `1cc4e193f` then `e3fc6e498`; `8d1f47d76` is test-only
- rollback stage 1: `1c4c8ae05` then `410960d81`

## Subagent log

- explore -> Stage 2 fact sheet -> verified: per-instance bind, pure `CanAdvance`, allocating
  `Due`/`Next`, no `StartedAt`, stateless act-6-to-8 registry row.
- Software Architect -> Stage 2 GO-WITH-CHANGES -> applied: inherit `BossEncounter`, bind once in
  the initialized block, no per-step `Due`, `now - startedAt` for the trigger, internal factories,
  one ownership test.
- Code Reviewer -> Stage 2 diff -> APPROVE, no blockers. Applied: `startedAt` and `Bind` read the
  same area clock in one synchronous block; the model test now also proves the timeline's fired
  flags are per instance; `Fight`/`Tick` carry dispatch-only comments.
- explore -> Stage 3 fact sheet -> verified: `AtlasBosses.Tick` per player at `GameModule.cs:320`;
  `TickFight` binds only the caller under `Gate`; `Bind` idempotent; `SwingWith` mutates then
  `_ = Run`; `IntentExecutor.Start` rejects an active body; Sirus has two real paths.
- Software Architect -> Stage 3 GO-WITH-CHANGES -> applied: host runs Atlas in every area, bind
  all viewers, cancel-and-replace swings, creator bar fix, Stop cancel/area.
- Code Reviewer -> Stage 3 diff -> BLOCKING: creator appended to `players` twice. Fixed with
  `players.Contains`; `Stop` now locks and uses the creation area. Re-review/regression suite green.

## Open questions

- Late-joiner boss bar: `AreaShown.BossBars` is per area and `ShowBossLifeBar` sends per player, so
  a second viewer does not get a second `boss_life_bar`. Pre-existing for all `EnsureBossBar` users;
  belongs to the multi-viewer bind work of stages 3-4.
- "Boss runs in place": movement code is untouched; `CastAction` orders a zero-length walk at the
  boss's own cell for casts. Reproduce on base before calling it a regression.
- Residual stage-1 risk: `Tick` stays public and mod-callable; a mod calling it in production can
  double-step with the host. Documented hardening is a `bool Stepping` skip, not implemented.
