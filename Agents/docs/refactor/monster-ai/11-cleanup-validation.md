# Stage 10 — Cleanup and final validation

Status: Planned
Depends on: all previous stages
Unblocks: merge
Feature flag: remove `Game_AI_NEXT`, `Game_AI_LOD`, `Game_AI_TRACE` switches
Last updated: 2026-12-03

## Goal

Remove the legacy paths and temporary scaffolding, validate the whole refactor
in-game, update the repository docs/status, and prepare the PR.

This is the only stage where deleting old code is allowed.

## Why now

Every previous stage keeps the old path selectable so rollback is cheap. Once the
new path is proven, keeping both paths becomes a maintenance burden and a source
of divergence.

## Scope

- Remove `Game_AI_NEXT` and `Game_AI_LOD` branches.
- Delete the old planner/selector/controller adapters.
- Remove obsolete AI fields from `SpawnedMonster` only if no mod/API uses them;
  otherwise keep them as `[Obsolete]` wrappers for one release.
- Delete temporary characterization tests; keep the permanent regressions.
- Update `Agents/status/` (one line) and `Agents/roadmap/` if applicable.
- Update `Agents/docs/refactor/monster-ai/` results.
- Run Data, Core, and Gateway suites.
- Run a live client test and `PerfBench`.
- Prepare the PR with the required checklist.

## Non-goals

- No new AI features.
- No tuning of boss fights in this stage.
- No protocol changes.
- No unrelated cleanup.

## Current state

After stage 9 the repository has:

- new brain/planner/selector/scheduler paths;
- old paths behind `Game_AI_NEXT=0`;
- temporary characterization tests;
- stage docs with results.

## Tasks

1. Delete the old planner/selector/controller path.
2. Remove feature flags.
3. Remove obsolete fields or mark them for a later release.
4. Delete temporary tests; keep at most two permanent regressions.
5. Update the stage docs with final results and the commit list.
6. Update `Agents/status/` with one line.
7. Update/remove `Agents/roadmap/` entries for AI.
8. Run:
   - `dotnet build` on the solution;
   - Data suite;
   - Core suite;
   - Gateway suite;
   - `PerfBench planner` and `busy`;
   - live client test via `scripts/dev/live.ps1`.
9. Verify hot reload: reload the Game module in a live session and confirm a
   boss/ordinary monster recovers.
10. Verify mod binary compatibility: load an old compiled mod.
11. Prepare the PR with `.github/pull_request_template.md`.
12. Commit the stage.

## Acceptance criteria

- No legacy AI path remains.
- No temporary feature flag remains.
- All suites pass.
- Live client test shows no AI regression.
- `PerfBench` is no worse than baseline; LOD shows an improvement at scale.
- Hot reload works.
- An old compiled mod still loads.
- `Agents/status/` and docs are updated.
- The PR description names the layer (`Module`), the stages, and the tested
  base/head commits.

## Validation matrix

| Check | Command / location | Expected |
|---|---|---|
| Build | `dotnet build` | Success |
| Data suite | `tests/GameServer.Gateway.Tests` filter | Green |
| Core suite | per repo script | Green |
| Gateway suite | per repo script | Green |
| Planner perf | `PerfBench planner` | No worse than baseline |
| Busy perf | `PerfBench busy` | No worse; better at scale |
| Live client | `scripts/dev/live.ps1` | No desync, no stuck monsters |
| Hot reload | reload Game module | State recovers |
| Mod compat | old compiled mod | Loads and runs |

## Tests

Permanent regressions to keep:

- `MonsterAi_Melee_Contact_And_Recovery` — no lost/double hit.
- `MonsterAi_Lockstep_And_Predictive_Same_Outcome` — netcode parity.

Optional third: `Boss_Phase_Transition_Parity` if it is stable and fast.

## Risks and rollback

| Risk | Mitigation |
|---|---|
| A late regression appears | Revert the cleanup commit; old path is gone, so revert the last stage first |
| Mod compatibility breaks | Keep obsolete wrappers one release; test a compiled mod |
| Hot reload breaks | Test reload before deleting the old path |
| Performance regression | Compare `PerfBench`; keep LOD tuning commit separate |
| Docs/status drift | Update in the same PR |

Rollback strategy:

1. Revert the cleanup commit.
2. If the issue is in the new path, revert the responsible stage commit.
3. If needed, restore the old path from the last commit before stage 7.
4. Do not rewrite history on a shared branch.

## Context capsule

- [Plan](PLAN.md)
- [Context](00-context.md)
- [Review checklist](../../dev/review-checklist.md)
- [PR checks](../../dev/pr-checks.md)
- [Releases](../../dev/releases.md)
- [Performance](../../dev/performance.md)
- [Live testing](../../dev/live-testing.md)

## Commit checkpoint

```
refactor(monster-ai): remove legacy AI path (stage 10)
test(monster-ai): keep permanent AI regressions (stage 10)
docs(monster-ai): record final results and status (stage 10)
```

## Result

_To be filled when the stage is complete._

Record:

- PR link
- tested base commit
- tested head commit
- suite results
- live test date and area
- `PerfBench planner` before/after
- `PerfBench busy` before/after
- known follow-ups
