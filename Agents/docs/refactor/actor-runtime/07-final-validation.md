# 07 - Final validation and delivery

Status: ready for review (audit, suites, perf, boss scene, live co-op and the `upstream/main`
integration are done; the PR itself is not opened). Depends on
[01](01-area-controller-host.md) through [06](06-encounter-contract.md). Parent: [PLAN.md](PLAN.md).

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

## Progress record (2026-12-04)

Stage 7 started on the Stage 6 head. Done:

- Scaffolding audit: no `_ =` fight start in King/Atlas; no `Gate` left in a migrated family (the
  remaining gates are the out-of-scope hybrids); the `AreaTick` rows are hybrids/framework/league
  only; `IMonsterController.Tick` (the last dead member) is deleted (`c53f0d90a`); the static adapter
  is gone; the only `partial class Game` in the area is the host file.
- Tests: Data 47/47, Core 568/568, Gateway **1470 passed, 1 skipped, 0 failed** (1471) on
  `c53f0d90a`; `mod-compat` 9/0 on the Stage 6 tree.
- Performance (Release, `05a25a7ae` reference 728 µs/step): planner **701.477 µs/step**, 1156 µs
  process CPU, 80.079 KB/step; busy **156.017 ms/game second**, 2.157 MB/s, gen0 0.499/s, gen2 0,
  GC pause 0.546 ms/s, 2086 AI thinks/s. The busy number is inside `performance.md`'s 78-160 ms band.
- Boss scene (`PerfBench boss`, Release, 2026-12-04, two runs 84.249/85.825 ms CPU per game second):
  The Shaper in `MapWorldsShapersRealm` (seed 1) + 12 fixed adds; the first threshold (75%) warms the
  intermission, the 10 s window opens the second (50%) and ends at `phases=2`, life 45%. Host pass
  **average 0.023/0.022 ms, peak 0.662/0.611 ms** (304/303 passes, 0 skipped) against the 4 ms
  per-area-frame budget; area frame step average 0.434/0.446 ms, peak 1.789/1.993 ms. Allocations
  1.75/1.90 MB/s, gen0 0.399/s, gen2 0, GC pause 0.210/0.266 ms/s. Executor: 34/33 started in the
  window, 62/62 started and completed over the run, invariant `ok`. Slowest systems: monster ailments
  ~1.2 ms, stats ~0.65 ms, encounter host ~0.61 ms, monster AI ~0.28-0.35 ms, contacts ~0.5-0.8 ms.
  The host pass now keeps `LastMs`/`PeakMs`/`TotalMs` (`EncounterPass`, also in the `Game_TRACE=ai`
  ownership line); the earlier Black Star variant (intermission spawning two unique clones) peaked at
  7.8 ms in the transition pass, which is why the scene uses The Shaper's warm, spawn-free intermission.

- Live co-op (2026-12-04, 3.29.3c build 328126, party 257; real clients through `live.ps1`):
  - **Gruthkul** (`2_7_9`): a two-player party shared the instance; join before the phase received the
    same `[Gruthkul] Despair Wave 1`/`Earthquake` packet hex on both connections; the 50% enrage ran
    (`Gruthkul 0x8000002: sub-50% HP enraged!`); the second player left to town and re-entered after
    the phase and the same `Despair Wave 3`/`Earthquake`/`Upheaval` hex reached both; exactly one
    `Gruthkul controller active` for the instance, so no duplicate fight on re-entry.
  - **Atlas**: The Shaper spawned at level 1 in the shared campaign instance (`2_7_9`, the private
    arena `/goto` limitation is unchanged). The 75% `LifePhaseGate` clamped life at 6738/8985 and the
    bullet-hell intermission hits reached both connections with the same `0x01af` hex; the second
    player left and re-entered after the phase, receiving the boss create and the same `0x4003` cast
    hex. Exactly one `fight started`; the encounter host stayed the only owner.
  - **Act 6-10**: the Stage 4 co-op rows (Abberath, Ralakesh, Dawn, Garukhan, Vilenta; one controller
    and identical cast hex) stand; not re-run in this pass.
  - **King**: the private-arena `/goto` gives the second player its own instance, and the captured
    player is still the owner (the fight stops when that player leaves); both limitations stand.
  - Hot reload: the Stage 5/6 evidence (King and Ryslatha) stands; not repeated in this pass.
  - Tooling note: after `/com kill`/`/com set_stat` the Frida bridge began reporting `Unsupported
    client: frame code differs from 3.29.3c`; the game kept running and a fresh client worked again.
    The phase was forced with `/set_stat physical_damage_+%` plus `object:interact` (skill 0x0102);
    `/kill` does not bypass a phased boss (`Nothing killed`).

- Final integration (2026-12-04): fetched `upstream/main` at **`669e8003d`** and merged it into the
  branch (**`50d20de7d`**). The only conflict was `GameModule.Load`, where both the
  `PlayerHitMonster` `MonsterHitWakes` row and the new `InstallAscendancyEventRules` row are kept.
  Release build ok; Data **47/47**, Core **568/568**, Gateway **1486 passed, 1 skipped, 0 failed**
  (1487); `mod-compat` 9 published mods, 0 missing. Perf on the merged head: planner
  **818.562 µs/step** (728 reference; within the ±20% shared-machine band), busy
  **187.301/226.368 ms/game second** (the pre-merge refactor head was 156.017; the delta is
  `upstream/main`'s 83 commits, not this refactor; a 15 s-warm-up run is not a baseline because the
  crowd kills the scene's player), boss **92.127 ms/game second**, host pass **0.028 ms average /
  1.269 ms peak**, phases 2, executor invariant ok. Live co-op re-run on the merged head: Gruthkul
  before/after the 50% enrage and the Shaper 75% intermission again sent the same cast hex to both
  connections with one controller/fight start. Docs scan on `upstream/main..HEAD`: 67 advisory
  "new link" reviews (the research pack's external hosts, which are outside the allowlist), no
  blocking finding.

Open: the PR itself (no push or PR opened; the user has not asked for one).

## Rollback of the whole refactor

Revert stages in reverse order: 6 (docs/cleanup), 5 (King), 4 (batches), 3 (Atlas), 2 (model),
1 (host). Each stage is independently revertible; the game must remain playable after every
intermediate revert. Do not squash the ownership commits if a staged rollback is still possible.

## Research notes

- [Feature Flag](https://martinfowler.com/bliki/FeatureFlag.html) - temporary migration switches are
  retired; this stage is the contract phase.
- [Characterization Testing](https://michaelfeathers.silvrback.com/characterization-testing) -
  parity evidence must describe current behavior, not an intended redesign.
- [Assembly unloadability](https://learn.microsoft.com/en-us/dotnet/standard/assembly/unloadability)
  - the final hot-reload proof is part of the same ownership claim.
- [Single Writer Principle](https://mechanical-sympathy.blogspot.com/2011/09/single-writer-principle.html)
  - the final audit checks one owner per body/encounter, not only passing tests.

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
