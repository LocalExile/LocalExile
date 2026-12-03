# Monster AI refactor

This folder is the working memory for the monster AI refactor. It exists so the
work can survive context loss, hand-offs, and long pauses.

Plan documents are complete as of 2026-12-03. Stage 0 (`01-safety-net.md`) is
done: deterministic harness, five characterization tests, `Game_AI_NEXT` flag,
full Gateway suite green, and fresh `PerfBench` baselines recorded. Stage 1
(`02-blackboard-state.md`) is done as the model + write-mirror slice: the brain,
`RuleTable` store, transitions, and mirrored planner writes for aggro, target,
flee, and return. Target/aggro reads and action generation move to stages 2 and
3 by the documented handoff. Stage 2 is done: perception, the legacy rule
extracted, decoy/taunt/priority-aware-nearest selectors, the composite behind
`Game_AI_NEXT`, and all boss `NearestLivingTarget` calls centralized. Stage 3
(planner and intents) is done: `PlanMonsterAi` is a two-line facade, the pass is
split into phases, and movement/action intents are wired. Stage 4 (ability
selector) is done: ability definitions, ordered policies, the legacy/utility
seam behind `Game_AI_NEXT`, and a parity corpus over synthetic and real boss
kits. Stage 5 (controller registry) is done: one registry owns controller
resolution and scripted skill lists, Atlas tick and King bind run through it,
and the old hard-coded list and `??` chain are gone. Per-player cleanup is
handed to the area-owned Stage 7. Stage 6 (phases and timeline) is done: the
shared trigger/phase/timeline model is in place and Gruthkul's enrage is the
first proof migration. Atlas/Sirus/King stay in Stage 7, where the area owns
lifecycle. Stage 7 (scheduler and ownership) is done: one area-owned pass and
one area cadence replace per-player `AreaAis` on the new path, and the scheduler
is the think clock. `AreaAis` remains only for `Game_AI_NEXT=0`. The final build
ran a 28-minute churn soak (14 685 actions, clean invariant); the formal
one-hour build soak moves to Stage 10 validation. Stage 8 (AI LOD and
performance) is done: idle brains think slower (LOD is now unconditional), wake
on damage/approach/alerts, and the area pass and synchronous path requests are
budgeted. Engaged combat keeps the old cadence; async path workers are deferred.
Stage 9 (debug and tests) is done for the Core API: `Game.Snapshot`, an opt-in
bounded trace with ability scores, a timeline view, and a deterministic
stale-swing replay; the full-suite gate also exposed and fixed an executor
bookkeeping race. The `/ai` command in `gm-commands` is a LocalExile-Mods
follow-up because the name is taken and that checkout has unrelated work.
Stage 10 (cleanup) removed `Game_AI_NEXT`/`Game_AI_LOD`, `AreaAis`, the
per-player pass, and the legacy selectors; the AI suite stays under
`extra-tests`. Data/Core/Gateway are green; the formal one-hour flagless soak
(39 207 actions, clean invariant), hot reload, and 9-mod compatibility all pass.
The refactor is complete; the next work is boss/ability migration onto the
existing `BossEncounter`/timeline seam.

## Read in this order

1. [`CONTEXT-SNAPSHOT.md`](CONTEXT-SNAPSHOT.md) — the lossless current-state
   snapshot: done stages, code map, decisions, commands, links, and next work.
2. [`PLAN.md`](PLAN.md) — the high-level plan, stage order, dependencies, and
   exit criteria.
3. [`00-context.md`](00-context.md) — the original architecture map, invariants,
   baseline metrics, glossary, and research links.
4. The current stage file (linked from `PLAN.md`).

## Status

| Stage | File | Status |
|---|---|---|
| Snapshot | [`CONTEXT-SNAPSHOT.md`](CONTEXT-SNAPSHOT.md) | Current |
| Plan | [`PLAN.md`](PLAN.md) | Active |
| Context | [`00-context.md`](00-context.md) | Active |
| 0. Safety net | [`01-safety-net.md`](01-safety-net.md) | Done |
| 1. Blackboard and state | [`02-blackboard-state.md`](02-blackboard-state.md) | Done (model + write mirror) |
| 2. Perception and targeting | [`03-perception-targeting.md`](03-perception-targeting.md) | Done |
| 3. Planner and intents | [`04-planner-intents.md`](04-planner-intents.md) | Done |
| 4. Ability selector | [`05-ability-selector.md`](05-ability-selector.md) | Done |
| 5. Controller registry | [`06-controller-registry.md`](06-controller-registry.md) | Done |
| 6. Phases and timeline | [`07-phases-timeline.md`](07-phases-timeline.md) | Done |
| 7. Scheduler and ownership | [`08-scheduler-ownership.md`](08-scheduler-ownership.md) | Done (accelerated soak; formal 60-min in Stage 10) |
| 8. AI LOD and performance | [`09-ai-lod-performance.md`](09-ai-lod-performance.md) | Done (async path workers deferred) |
| 9. Debug and tests | [`10-debug-tests.md`](10-debug-tests.md) | Done (Core API; `/ai` in gm-commands deferred) |
| 10. Cleanup and validation | [`11-cleanup-validation.md`](11-cleanup-validation.md) | Done |

Update this table when a stage starts, pauses, or finishes.

## Commit protocol

- One stage document per commit while the plan is being written.
- One coherent code change per commit while the plan is being executed.
- Conventional Commits, English messages. Examples:
  - `docs(refactor): add monster AI safety-net stage`
  - `refactor(monster-ai): extract monster blackboard`
  - `test(monster-ai): add planner characterization traces`
- Every commit message names the stage, e.g. `(stage 2)`.
- Do not mix stages in one commit. If a change crosses stages, stop and split it.
- Keep the working tree clean apart from unrelated user changes. Never commit
  `Client/`, `data/`, secrets, or unrelated untracked files.

### Rollback

- Revert a single commit: `git revert <sha>`.
- Roll back a whole stage: revert its commits in reverse order.
- Roll back the plan documents: revert the `docs(refactor)` commits.
- Runtime rollback: the refactor should keep the old path behind a feature flag
  until the new path passes the stage acceptance criteria. The flag is named in
  the stage document.

## If context is lost

1. Read `PLAN.md` and `00-context.md`.
2. Run `git log --oneline -- Agents/docs/refactor/monster-ai` to see the path.
3. Read the current stage file and its "Context capsule" section.
4. Check the stage's acceptance criteria before writing code.
5. If the stage is half-done, prefer finishing it over starting the next one.

## Rules that do not change

- The `Game` module owns game rules; the Gateway framework owns plumbing.
- No new module or assembly for AI. Keep the work inside
  `Modules/Core/Game/Monster/`.
- Hot reload must keep working. State that must survive reload lives in
  `Player`, `Area`, or `InstanceState`; caches use `RuleTable`.
- Mod binary compatibility is a hard constraint. `Game` keeps its public facade;
  new implementation types are `internal` unless a mod needs them.
- The real client is the source of truth for protocol behavior. Verify gameplay
  changes in-game and in `logs/`.
