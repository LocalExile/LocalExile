# Session state

Updated: 2026-12-04 (stage 1 delivered; stage 2 recon done)
Branch: `refactor/actor-runtime-stage-1`; code head `55d1e6efd`, this docs commit on top
Local base commit: `18ec3c584` (planning docs head)
Active stage: 1 delivered -> 2 ready for design review
Stage status: stage 1 delivered (solo, co-op, hot reload, suites); stage 2 planned

## Goal of this stage

One area-owned encounter host steps Gruthkul once per area frame instead of once per player by
`GameEvents.AreaTick`, with the same behavior, packets and phase timing, and no `Gate`.

## Research absorbed

- Legacy Seam -> the host is the seam; `Tick` stays callable while `HostStep` is the new path; only
  Gruthkul moved -> `AreaEncounterHost.cs`, `GruthkulEncounter.cs`.
- Branch by Abstraction -> the old `AreaTick` registration is deleted in the migration commit, not
  left as a second owner -> `Act6To8Encounters.cs:108`.
- Update Method -> one pass per area frame at `AreaPhase.Ai`, order 1; update order and packet
  order are part of the contract -> `MonsterAiSystem.cs:80`.
- Keep async methods alive / TAP -> the pass task is stored, a busy pass skips, a fault is observed
  and logged; no `_ =` introduced -> `EncounterPass`.
- Single Writer Principle -> the host is the only production caller; `Fight.Gate` removed rather
  than kept "just in case" -> `GruthkulEncounter.cs:56-76`.
- Characterization Testing -> the existing AI suite is the parity harness; one new test proves the
  pass guard, not the fight's authored behavior.
- Conflict resolved: the architect asked for an `AsPlayer` AsyncLocal restore. A probe showed
  async method builders already restore the caller context, so no restore was added and the
  stage doc no longer claims one. The server's frame/lockstep rules also override any general
  advice to await the ordinary AI pass.

## Done

- Commit `410960d81` feat(actor-runtime): add the area encounter host
  (`AreaEncounterHost.cs`: runtime, `EncounterPass`, area table, entry, trace counters; registration
  after `"monster ai"`; empty dispatch, AI fast set 132/132 unchanged).
- Commit `1c4c8ae05` refactor(gruthkul): step from the area host (`Tick`/`HostStep`/`StepOnce`,
  `Fight.Gate` deleted, `AreaTick` registration removed; leaving/cleanup kept).
- Commit `55d1e6efd` test(actor-runtime): reject a second encounter pass.
- Solo live and hot reload evidence collected on 2026-12-04 (details in the stage doc):
  one controller pass per instance, boss bar, casts on cadence, `hostSkipped=0`,
  `invariant=ok`, clean host reset after a module reload.
- Design review, code review and probe results recorded below.

## In progress

- Stage 1 is delivered. Stage 2 recon is complete; design review is the next step.

## Blocked

- Nothing for stage 1.
- Stage 2 implementation is held until its design review answers the per-instance `BossEncounter`
  and timeline questions.

## Next exact action

- Run the `Software Architect` design review for stage 2 using the recon facts, then implement the
  smallest commit (`GruthkulPhases.New()` / `GruthkulTimeline.New()` definitions).

## Evidence

- suites: solution build 0 warnings/0 errors; Data 47/47; Core 568/568; AI fast set 132/132 baseline
  and 133/133 after the migration; Gateway stage gate 1463 passed / 1 skipped / 0 failed
  (`PublishedGmCommandsTests.Published_mod_sends_position_and_death_screen`)
- live solo: `2_7_9` instance 2; one `Gruthkul controller active`, boss bar packet, wave/quake/
  upheaval on cadence with no duplicates
- live co-op: party instance 2; one controller; one action per cast, sent once per viewer; late
  joiner bar is a pre-existing `AreaShown.BossBars` gap, not a host regression
- live trace: `host=573/1173/1773`, `hostSkipped=0`, `invariant=ok` at frames 600/1200/1800
- hot reload: module rebuilt while the Gateway ran; host reset `host=5` -> `host=574`, new
  controller pass, no stale casts, `invariant=ok`
- perf: n/a for stage 1
- rollback range: `1c4c8ae05` (Gruthkul migration, revert first) then `410960d81` (host)

## Subagent log

- explore -> Stage 1 fact sheet -> verified: caller list, Gate usage, AsPlayer context, View/Paused
  semantics and the stale doc line refs all match the code. Two findings changed the design:
  the pass must run inside `AsPlayer`, and `View` alone is not a sufficient runner check.
- Software Architect -> design review -> GO-WITH-CHANGES; verified its corrections: `AsPlayer` has
  no finally-restore (`MonsterAiSystem.cs:310-318`), pause is solo-only (`Connection.cs:47-52`),
  controllers are excluded from the planner (`MonsterPlanPhases.cs:282`), internals are visible to
  tests (`Game.csproj:7`). Its AsyncLocal-restore recommendation was rejected after an empirical
  probe (async builders restore the caller context); no shared `AsPlayer` change was made.
- Code Reviewer -> diff review -> APPROVE, no blocking findings. Applied: single `EncounterIn`
  predicate, `Idle` renamed `Current`, test asserts the rejected delegate never ran, `Tick` keeps
  its runner check via `runnersOnly`, doc claims corrected.
- explore -> Stage 2 fact sheet -> verified: `BossEncounter` is per-instance safe; `Bind` registers
  per monster; `CanAdvance` is pure; `Due`/`Next` allocate; `BossBars` is per area (co-op gap);
  no `StartedAt` field; Gruthkul has no controller row (the act-6-to-8 predicate matches it).

## Open questions

- Late-joiner boss bar: `AreaShown.BossBars` is per area and `ShowBossLifeBar` sends per player, so
  a second viewer does not get a second `boss_life_bar`. Pre-existing for all `EnsureBossBar` users;
  belongs to the multi-viewer bind work of stages 3-4, not to stage 1.
- "Boss runs in place" reported during the co-op run. Movement code is untouched; `CastAction`
  orders a zero-length walk at the boss's own cell for casts. Reproduce on base `18ec3c584` and on
  the branch with the same area/seed before calling it a regression.
- Residual stage-1 risk: `Tick` stays public and mod-callable; if a mod calls it in production it
  can double-step with the host. The documented hardening is a `bool Stepping` skip, not
  implemented.
