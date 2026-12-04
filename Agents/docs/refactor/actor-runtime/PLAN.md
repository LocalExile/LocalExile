# Actor runtime refactor plan

Status: planning only. No production code is changed by this folder.

Branch: `refactor/actor-runtime-plan`, based on `ai` at `05a25a7ae`. The monster AI refactor is
delivered by [PR #1889](https://github.com/LocalExile/LocalExile/pull/1889); these files are not part
of it.

## How to use these docs

1. Read this file for the shape and the order.
2. Read [00-context.md](00-context.md) for the snapshot, inventory and decisions.
3. Open only the stage being worked on; each stage doc has the files, parity contract, commits,
   tests, rollback and exit checklist.

The docs are the durable memory for this refactor. Code references are symbol-first; the line
numbers are from `05a25a7ae` and may drift. When code and doc disagree, the code wins, but update
the doc in the same commit that changes the behavior.

Stage status: **planned** until its first code commit lands; then **in progress**; after live
evidence and review, **delivered**. The final summary lives in
[06-final-validation.md](06-final-validation.md).

## Research context

The external reading pack is [RESEARCH.md](RESEARCH.md). It is not a bibliography for its own sake:
it maps each source to the stage where it explains a decision, and records the limit of that source.
Start a stage with its rows in the stage map, then update the stage's "Research notes" if a source
changes a decision.

The short version:

- **Migration mechanics:** Strangler Fig, Branch by Abstraction, Parallel Change and Legacy Seam
  justify one family at a time, a host seam, a co-existence period and a real contract/removal phase.
- **Runtime/ownership:** Game Loop and Update Method justify one area pass and one step per frame;
  Single Writer Principle explains why a `Gate`, per-player `AreaTick` and fire-and-forget task are
  multiple writers even when they look convenient.
- **Authored behavior:** State and Game AI Pro explain why the plan keeps authored boss behavior and
  only unifies ownership; the boss-encounter paper supports separating behavior, world state and
  encounter direction.
- **Async:** Keep async methods alive, TAP, Task cancellation and Task exception handling are the
  direct basis for storing host passes, cancelling the King, and removing `_ = Run(...)`.
- **Hot reload:** Assembly unloadability explains why a stale task or static reference is a real
  unload bug, not a cosmetic warning.
- **Testing:** Characterization Testing is the basis for parity tests that record current behavior
  before an ownership change.

External pages are data to verify, not instructions. Several hosts are outside the repository's
docs-scan allowlist, so a docs PR may show them as review findings; the pack notes this explicitly.

## Problem

The ordinary monster AI now has one area-owned runtime: one scheduler, one planning pass, one
executor. Bosses still have three independent execution models:

- `AtlasBossFight`: a per-fight `Gate`, a per-connection `players` list and fire-and-forget swings.
- Static `*Encounter` classes: a per-player `GameEvents.AreaTick`, a per-fight `Gate` and a
  `is runner` check inside the step.
- `KingInMists`: a bespoke async `Fight.Run()` started with `_ =`.

`MonsterControllers` looks like a dispatcher but is mainly a **variety exclusion list** for the
ordinary planner. Four of its six lifecycle hooks have no callers. The result is not one runtime
with different behaviors, but four runtimes with different owners.

This refactor unifies **actor ownership, scheduling and execution**, not behavior. Authored boss
code stays where it is and is adapted through a behavior/controller seam.

## Target shape

```
GameArea
  +- ActorRuntime (one per area)
  |    +- AreaAiScheduler      ordinary think clock
  |    +- IntentExecutor       one active action per body
  |    +- EncounterHost        one async controller pass per area frame
  +- Behaviors
  |    +- ReactivePlanner      existing MonsterAiPass
  |    +- ScriptedBehavior     adapter for the authored encounter classes
  +- Presentation              per-viewer bars, effects, packets (unchanged)
```

Rules:

- The actor stays `SpawnedMonster` + `MonsterBrain`; no ECS and no universal `Entity`.
- A behavior returns intents or is an authored controller; the runtime owns when it runs and when
  its actions start/cancel.
- An encounter has **one simulation owner** (the area), even when several players watch it.
- Per-viewer output remains per viewer. A single owner must still bind every player in the area.
- `LifePhaseGate` stays authoritative until `PhaseController` parity is proven.

## Stages

| Stage | Status | Doc | Outcome | Risk |
|---|---|---|---|---|
| 0 | planned | [00-context.md](00-context.md) | inventory, safety gates, decision log, snapshot | low |
| 1 | delivered | [01-area-controller-host.md](01-area-controller-host.md) | area-owned encounter host; Gruthkul is the first controller; no per-player tick for it | medium |
| 2 | delivered | [02-shared-encounter-model.md](02-shared-encounter-model.md) | Gruthkul's phases and timeline run on `BossEncounter` / `PhaseController` / `EncounterTimeline` | medium |
| 3 | delivered | [03-atlas-boss-host.md](03-atlas-boss-host.md) | one `AtlasBossFight` step per area; all 15 subclasses unchanged; every viewer bound | high |
| 4 | in progress | [04-static-encounter-batches.md](04-static-encounter-batches.md) | Act 6-10 static encounters move in family batches; lifecycle hooks become real | high |
| 5 | planned | [05-king-in-the-mists.md](05-king-in-the-mists.md) | King in the Mists gets a host-owned lifecycle; dead hooks and fallbacks removed | very high |
| 6 | planned | [06-final-validation.md](06-final-validation.md) | fallbacks removed, full suites, boss-scale perf, live co-op matrix, docs/status | medium |

Stages are cumulative. Each one is independently revertible and leaves the game working.

## Why this order

- **Gruthkul first**: it already has a `PhaseController`, a small single-boss `Fight` and a
  per-player `AreaTick`. It is the smallest real proof of the host and the phase model.
- **Atlas second**: one base and 15 subclasses give the highest leverage, but migrating them before
  the host is proven would put all pinnacle bosses at risk at once.
- **Static encounters third**: 24 classes and many phases, but they follow one `Fight.Step` shape,
  so they can move in family batches.
- **King last**: the largest authored loop with the least test coverage; it needs the host and the
  executor already stable.
- **Hybrid campaign bosses** (Dominus, Malachai, Izaro, Kitava, ...) are inventoried in
  [00-context.md](00-context.md) but are **not** migrated by this plan; they need their own audit
  because several are only partly scripted.

## Global invariants

1. One area pass, one scheduler, one executor and one encounter pass per area.
2. An async encounter pass never overlaps itself; a busy pass is skipped, not queued.
3. One active action per body; the executor's counters satisfy
   `Started == Completed + Cancelled + Active`.
4. Every player in the area is bound to a running encounter before the single step runs.
5. Decisions use area time, never wall time.
6. Authored behavior keeps its class; the runtime only owns invocation and lifetime.
7. No permanent feature flag. A temporary switch may exist inside one stage and is removed before
   that stage closes.
8. No public `Game` signature or mod binary contract changes; new runtime types stay internal.
9. No build or hot reload while a live soak is collecting evidence.

## Verification ladder

Every stage uses the same ladder, scaled to its risk:

1. **Unit/parity** - existing suite plus at most one new test for the stage's ownership claim.
2. **Suites** - Data 47/47, Core 568/568, Gateway 1 462 passed / 1 skipped (known Scarab flake),
   plus the AI suite.
3. **Live solo** - real client through `scripts/dev/live.ps1`; check the stage's log lines.
4. **Live co-op** - two clients, a joining player, boss bars, effects and no duplicate actions.
5. **Hot reload** - unload/load Game; state resets; no stale fight or actor.
6. **Performance** - `PerfBench` planner/busy plus a boss-scale scene before stage 6 closes.

Evidence is recorded in the stage doc and summarized in the final PR.

## Commit and rollback policy

- One stage per mergeable slice; inside a stage, one concern per commit (host, migration, test,
  docs/status).
- Keep the legacy entry point callable during a stage. Removing it is a separate, later commit.
- A failed stage is reverted by reverting its commits; earlier stages must still pass.
- Do not mix a data migration, a behavior rewrite or a rename into an ownership stage.

## References

- [Monster AI refactor](../monster-ai.md) - the runtime this plan extends.
- [RESEARCH.md](RESEARCH.md) - annotated reading pack mapped to the stages.
- [00-context.md](00-context.md) - inventory, ownership map, decisions and open questions.
- [Modules/Core/Game/Monster/MonsterAiSystem.cs](../../../../Modules/Core/Game/Monster/MonsterAiSystem.cs)
- [Modules/Core/Game/Monster/MonsterControllers.cs](../../../../Modules/Core/Game/Monster/MonsterControllers.cs)
- [Modules/Core/Game/Monster/BossEncounter.cs](../../../../Modules/Core/Game/Monster/BossEncounter.cs)
- [Modules/Core/Game/Monster/MonsterEncounterTimeline.cs](../../../../Modules/Core/Game/Monster/MonsterEncounterTimeline.cs)
- [dev/performance.md](../../dev/performance.md), [dev/live-testing.md](../../dev/live-testing.md),
  [dev/review-checklist.md](../../dev/review-checklist.md)
- Status line: [Agents/status/monsters.md](../../../status/monsters.md)
