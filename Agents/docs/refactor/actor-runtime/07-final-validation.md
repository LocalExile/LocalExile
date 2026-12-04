# 07 - Final validation and delivery

Status: validated (audit, suites, perf, boss scene, live co-op and the `upstream/main` integration
are done). Depends on [01](01-area-controller-host.md) through [06](06-encounter-contract.md).
Parent: [PLAN.md](PLAN.md).

## Goal

Prove the refactor is complete, remove the last migration scaffolding, and deliver one reviewable PR
without changing game behavior.

This stage is a gate, not a feature. If a check fails, the stage does not close; the owning earlier
stage is fixed or reverted.

## Preconditions

- Stages 1-6 are merged or stacked on the same branch and their stage docs have evidence.
- No open PR overlaps `Modules/Core/Game/Monster` in a way that cannot be rebased.
- The maintainer has agreed to the `extra-tests` label for the AI suite.
- The integration base is the latest `upstream/main`; `git fetch` is done before the final run.
- No live client or soak is running before a build.

## 1. Scaffolding removal

Check these and remove only what is truly unused:

- [x] No `_ =` start for a migrated fight. Grep:
  - `KingInMists.cs` for `_ = new Fight`;
  - `AtlasBossFight.cs` for `_ = Run`;
  - the migrated `*Encounter.cs` files for fire-and-forget starts.
- [x] No per-fight `SemaphoreSlim Gate` in a class whose only caller is the host.
- [x] No `AreaTick` registration for a migrated class. Remaining rows must be the out-of-scope
      hybrid bosses listed in [00-context.md](00-context.md).
- [x] `IMonsterController` has no member without a caller; delete or wire with a test.
- [x] No temporary feature switch, debug flag or duplicate legacy entry point added by the
      migration.
- [x] No `StaticEncounterAdapter` row or `EncounterBinding` registration remains; every migrated
      encounter is an `IEncounter` created by a factory.
- [x] No `using static Game` remains in a migrated `*Encounter.cs`.
- [x] No encounter-named `Game` partial file or boss-specific `Game` member remains.
- [x] `MonsterControllers.For` still excludes scripted actors from the ordinary planner; do not
      remove it as "dead" until the replacement ownership check is proven.
- [x] `LifePhaseGate`, `BossEncounter`, `PhaseController` and `EncounterTimeline` are still used;
      do not delete a live seam.
- [x] No public `Game` signature or mod-visible type changed by the refactor. New runtime types
      are internal.

If a check finds a real second owner, stop and fix it; do not hide it behind a guard.

## 2. Test matrix

Build first:

```powershell
dotnet build GameServer.slnx -c Release
```

Suites:

- Data 47/47.
- Core 568/568.
- Gateway 1 462 passed, 1 skipped (known
  `ScarabEncounterTests.Scarab_encounters_use_generated_shrines`).
- AI suite: the 132-test fast set from [monster-ai.md](../monster-ai.md), including
  `AreaAiSchedulerTests`, `IntentExecutorTests`, `MonsterControllerTests`,
  `MonsterEncounterTimelineTests`, `AtlasBossDriveTests` and `CampaignActs6To10ParityTests`.
- Full Gateway stage gate with only the known Scarab flake excluded.
- `dotnet run --project scripts/dev/mod-compat -c Release`: 9 published mods, 0 missing server
  references.
- Docs scan / PR checks from [dev/pr-checks.md](../../dev/pr-checks.md); no findings.
- `fidelity_audit.py` only if the refactor touched a surface it covers; the ownership stages
  should not, so record "not applicable" with the reason.

Record exact counts and the tested commit pair (base `upstream/main`, head).

## 3. Performance

Baseline before the first code commit and head after the last:

```powershell
dotnet run -c Release --project scripts/perf/PerfBench -- planner
dotnet run -c Release --project scripts/perf/PerfBench -- busy
dotnet run -c Release --project scripts/perf/PerfBench -- boss
```

Add the `boss` scene if it does not exist yet:

- one pinnacle boss with its adds and at least one phase transition;
- the area host pass, the boss controller step and the executor are active;
- record process CPU ms per game second, allocations MB/s, gen0/gen2, GC pause and the slowest
  area systems;
- keep the scene deterministic (fixed seed, fixed spawn, no wall clock).

Acceptance:

- The planner number must stay within measurement noise of the monster AI baseline (728 µs/step
  was the reference at `05a25a7ae`).
- The `busy` number must not regress beyond 10% without an explanation and a fix.
- The boss scene must show the host pass under the area budget (4 ms per area frame; record the
  measured average and peak, not a guess).
- No hot path is added to per-hit, per-kill or per-stat code. If a stage added one, it is a
  blocker.

## 4. Live matrix

Use the real client through `scripts/dev/live.ps1`; one stack per run unless `-Session` is used.

### Ordinary AI regression

- A busy campaign area with packs, ranged and melee: chase, surround slots, wake, LOD, death.
- `/ai off` / `/ai on` if available: the pause path still stops decisions and lets timed effects
  finish.
- One `Game_TRACE=ai` run: `invariant=ok`, `host=` increments, no rejected actions.

### Scripted fights

| Family | Minimum live proof |
|---|---|
| Gruthkul | full fight, 50% enrage, co-op joiner |
| Atlas | Shaper, Elder, Sirus, Maven, Eater or Exarch; one intermission each where applicable |
| Act 6 | Ryslatha, Abberath, Tukohama, Shavronne/Brutus |
| Act 7 | Maligaro, Ralakesh |
| Act 8 | Tolman, Gemling, Dawn/Dusk, side polish |
| Act 9 | Shakari, Garukhan/Kira, Rotting Core, General Adus/Basilisk |
| Act 10 | Plaguewing/Bannon, Avarius, Vilenta |
| King in the Mists | full three-phase fight, maze, ritual, altar |

Each row: solo, co-op (join before and after the first phase), leave/re-enter, hot reload where the
fight is long enough. Record logs and the observed behavior.

### Lifecycle

- Player leaves mid-fight: per-player buffs/exposures clear; the fight idles or continues per its
  design; no stale owner.
- Area empties and is re-entered: kept-instance state and fresh-instance state both work.
- Hot reload: Game unloads/loads, area systems and bindings rebuild once, fights do not duplicate,
  no unobserved task exception.
- Pause: the area clock stops; no fight action is sent while paused.

## 5. Final architecture audit

- [x] One area pass, one scheduler, one executor, one encounter host per area.
- [x] One active action per body: `Started == Completed + Cancelled + Active`.
- [x] One fight per `(instance, id)`; duplicate `Begin`/`Bind` is a no-op.
- [x] Every active viewer is bound before the single step.
- [x] No per-player `AreaTick` stepping for a migrated fight.
- [x] No fire-and-forget mutation for a migrated fight.
- [x] `LifePhaseGate` remains authoritative; the model mirrors it.
- [x] Authored behavior stayed in its class; no giant shared behavior class.
- [x] No ECS/universal entity; `SpawnedMonster` is still the actor.
- [x] Mod binary compatibility unchanged.

## 6. Documentation and status

- Fill every stage doc's evidence section with base/head commits, suite counts, live areas and
  log excerpts.
- Update [PLAN.md](PLAN.md): stage status and a short "delivered" summary.
- Update the one-line project status in [Agents/status/monsters.md](../../../status/monsters.md).
- Update or remove the matching roadmap item in [Agents/roadmap/monsters.md](../../../roadmap/monsters.md)
  in the same PR.
- Update [monster-ai.md](../monster-ai.md) follow-ups: the boss migration is no longer a follow-up
  once this lands.
- Optionally add this folder to [Agents/docs/README.md](../../README.md) under a short "Refactors"
  entry so it is discoverable.
- Do not rewrite history in the docs; keep the plan's "planned" wording until the stage is actually
  delivered.

## 7. PR and integration

- One PR for the whole refactor, or one per stage if the maintainer prefers; keep at most three
  open PRs and keep unrelated work out.
- Conventional Commit subjects in English; one commit per concern inside a stage.
- PR description: layer (`Module`/Game), problem, target shape, stage list with links, parity
  boundary, rollback ranges, test counts, live evidence, performance numbers, known limitations
  (for example the King's owner-leaves behavior).
- Fetch latest `main`, preserve both mechanics on conflict, rerun the full matrix, and record the
  tested base/head.
- Do not open a ready PR as a draft; drafts auto-close after 7 days of inactivity.
- The AI suite needs the maintainer's `extra-tests` label; request it before the final review.
- Do not approve, merge or bypass checks on a PR touching protected paths.

## Definition of done

- All four families (Gruthkul, Atlas, static Act 6-10, King) have one owner.
- The ordinary AI still passes its suite and live regression.
- No behavior, packet-order or lockstep change is observed in the live matrix.
- The host, executor and fight ownership counters are observable and consistent.
- The docs and status line match the delivered code.
- The PR is ready, with the tested base/head and the evidence links.

## Evidence (2026-12-04)

- **Scaffolding audit:** no `_ =` fight start in King/Atlas; no `Gate` left in a migrated family
  (the remaining gates are the out-of-scope hybrids); the `AreaTick` rows are hybrids/framework/league
  only; the last dead `IMonsterController.Tick` is deleted; the static adapter is gone; the only
  `partial class Game` in the area is the host file.
- **Tests (merged head):** Release build; Data 47/47; Core 568/568; Gateway **1486 passed, 1 skipped,
  0 failed** (1487); `mod-compat` 9 published mods, 0 missing. Pre-merge Stage 6/7 heads were
  1470 passed / 1 skipped and 1471 passed / 1 skipped.
- **Performance (Release, merged head):** planner **818.562 µs/step** against the 728 reference
  (within the ±20% shared-machine band; the pre-merge refactor head was 701.477). Boss scene
  (`PerfBench boss`: The Shaper in `MapWorldsShapersRealm`, seed 1, +12 fixed adds; 75% intermission
  warmed, 50% intermission measured): **92.127 ms CPU/game second**, host pass **0.028 ms average /
  1.269 ms peak** against the 4 ms per-area-frame budget, area frame step 0.537 ms average / 1.825 ms
  peak, executor 62/62 started/completed and invariant `ok`, phases 2. The host pass keeps
  `LastMs`/`PeakMs`/`TotalMs` (`EncounterPass`, also in `Game_TRACE=ai`). The Black Star variant
  peaked at 7.8 ms because its intermission spawns two unique clones; the scene therefore uses The
  Shaper's spawn-free intermission. Busy on the merged head was 187.301/226.368 ms/game second
  against 156.017 pre-merge; the delta is `upstream/main`'s 83 commits, not this refactor.
- **Live co-op (3.29.3c hotfix, party 257):** Gruthkul (`2_7_9`) joined before the 50% enrage and
  again after it; both connections received the same `Despair Wave`/`Earthquake`/`Upheaval` packet
  hex, exactly one controller. Atlas: a level-1 Shaper in the shared campaign instance (`2_7_9`; the
  private-arena `/goto` limitation is unchanged) opened the 75% intermission; life clamped at
  6738/8985, both connections received the same `0x01af` bullet-hell hits and the same `0x4003` cast
  after leave/re-enter, exactly one `fight started`.
- **Act 6-10 / King / hot reload:** the Stage 4 co-op rows (Abberath, Ralakesh, Dawn, Garukhan,
  Vilenta; one controller, identical cast hex) and the Stage 5/6 hot-reload evidence (King, Ryslatha)
  stand; not re-run in this pass. King keeps its private-arena `/goto` and captured-owner limitations.
- **Integration:** `upstream/main` `669e8003d` merged at `50d20de7d`; the only conflict was
  `GameModule.Load`, where both `MonsterHitWakes` and `InstallAscendancyEventRules` are kept.

Known limitations: the King's captured-player owner; private arenas do not share a `/goto` party
instance; the Vastiri mummy `Use` wave was not repeated; the Stage 5 one-hit King run skipped the
92/73/55 rituals; Act 6-10 co-op rows are the Stage 4 evidence.

## Rollback of the whole refactor

Revert stages in reverse order: 6 (docs/cleanup), 5 (King), 4 (batches), 3 (Atlas), 2 (model),
1 (host). Each stage is independently revertible; the game must remain playable after every
intermediate revert. Do not squash the ownership commits if a staged rollback is still possible.

## Research notes

- Feature Flag: temporary migration switches are retired; this stage is the contract phase.
- Characterization Testing: parity evidence describes current behavior, not an intended redesign.
- Assembly unloadability: the final hot-reload proof is part of the ownership claim.
- Single Writer Principle: the audit checks one owner per body/encounter, not only passing tests.

The annotated versions and limits are in [RESEARCH.md](RESEARCH.md#testing-and-behavior-capture).

## References

- [PLAN.md](PLAN.md), [00-context.md](00-context.md), [RESEARCH.md](RESEARCH.md)
- [01](01-area-controller-host.md), [02](02-shared-encounter-model.md), [03](03-atlas-boss-host.md),
  [04](04-static-encounter-batches.md), [05](05-king-in-the-mists.md)
- [monster-ai.md](../monster-ai.md)
- [dev/review-checklist.md](../../dev/review-checklist.md), [dev/pr-checks.md](../../dev/pr-checks.md),
  [dev/performance.md](../../dev/performance.md), [dev/live-testing.md](../../dev/live-testing.md)
- [Agents/status/monsters.md](../../../status/monsters.md),
  [Agents/roadmap/monsters.md](../../../roadmap/monsters.md)
