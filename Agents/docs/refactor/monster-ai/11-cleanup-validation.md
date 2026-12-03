# Stage 10 — Cleanup and final validation

Status: Done (formal one-hour flagless soak, hot reload, and mod compatibility green; `/ai` in gm-commands is a LocalExile-Mods follow-up)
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

### Legacy removal (2026-12-04)

- `Game_AI_NEXT` and `Game_AI_LOD` are gone. `MonsterAiFlags.cs` is deleted.
- The legacy per-player path is deleted: `AreaAi`, `AreaAis`, and
  `AreaMonsterAi`. One area pass (`AreaMonsterAiNext`) runs unconditionally.
- The legacy selectors are deleted: `LegacyTargetSelector` and
  `LegacyAbilitySelector`. `MonsterTargetsLocked` always uses
  `DefaultTargetSelector`; `MonsterAbilitySelection.Select` always uses
  `UtilityAbilitySelector`. `BossKits.SelectLegacy` remains only as the parity
  corpus's test oracle; no runtime path calls it.
- Brain mirrors (`SetAggro`, `SetTarget`, `SetFleeing`, `SetReturningHome`,
  `Observe`) always write; spawn always registers a hostile body; target
  changes always cancel executor ownership; `MonsterAiActions` always starts
  swings through the executor (no `_ =` on the new swing path).
- LOD is unconditional (`MonsterAiThink`, `MonsterBrains.Wake`,
  `PathRequestQueue`). Engaged monsters keep the per-frame cadence.
- `RuleTableUsageTests` no longer exempts the deleted `Game.AreaAis`.

The new AI tests are kept as the regression suite for this refactor; the pull
request needs the maintainer's `extra-tests` label (132 net new AI tests). The
temporary-test deletion in the Stage 10 plan was waived by the author for this
refactor; the suite is the safety net for the legacy removal.

Final verification (2026-12-04):

- Data suite 47/47, Core suite 568/568;
- fast AI set 132/132;
- Gateway suite 1 452 passed, 1 skipped (known Scarab flake excluded);
- `PerfBench planner` 728 µs/step; `busy` 125.0 ms/game-second (flagless,
  within the 78–160 baseline).

#### Formal one-hour live soak (flagless build)

2026-12-04 01:00–02:00, `1_1_1`, regular client `AgentTest`, 38 bodies spawned
(Hungry Corpse melee + Blighted Pelter/Fated Siren ranged), `/god immune`:

```text
ai ownership area 113400: scheduler=21 planned=2540704 budgetHits=1 tickMs=0.249
paths=0 pathDeferred=0 started=39207 completed=39206 rejected=0 cancelled=0
active=1 pending=1 invariant=ok
```

- 39 207 executor-owned actions started and 39 206 completed;
- `rejected=0`, `cancelled=0`, invariant `ok` for the whole hour;
- one budget hit in the whole run (`tickMs` 0.15–0.25 ms normally);
- continuous melee swings and ranged casts, no AI/executor failure.

#### Hot reload

`dotnet build Modules/Core/Game/Game.csproj -t:Rebuild -p:BuildProjectReferences=false`
while the client was in game:

```text
[modules] unloaded Game
[modules] loaded Game 1.0.0 (feature, 282 hook(s))
ai ownership: scheduler=0 planned=0 ... started=79 ... invariant=ok
```

The reload clears the area `RuleTable`s, so the scheduler/executor counters
start over and existing bodies are unregistered (they still think because a
missing brain defaults to due, and `started` keeps growing). No crash, no stuck
monster, no AI exception. A reload therefore resets LOD bookkeeping for bodies
already in the area until they respawn; that is a known state-reset trade-off,
not a regression in the pass.

#### Integration base

After the soak, `upstream/main` had moved 54 commits. The branch was merged
(`4891197d6` → merge commit `e0b20dd42`). The only conflict was `ReviveMonster`
in `Monsters.cs`: the merge keeps the upstream `revivedFrom: original` and the
branch's `MonsterBrains.SetAggro` mirror.

Post-merge verification: build 0/0; Data 47/47; Core 568/568; Gateway **1 462
passed, 1 skipped**; a 2.5-minute live smoke in `1_1_1` with 20 bodies reached
`started=887 completed=887 rejected=0 cancelled=0 invariant=ok` and continuous
melee/ranged attacks. The one-hour soak above ran on the pre-merge head
`42d530b8a`; the merge adds upstream combat changes and one revive call, not AI
scheduling logic, so the suites and the merge smoke are the integration gate.

#### Published-mod compatibility

`dotnet build GameServer.slnx -c Release` then
`dotnet run --project scripts/dev/mod-compat -c Release`: 9 published mods,
**0 missing server references** (fastcampaign, globalchat, gm-commands,
itemquantity, itemrarity, liveeconomy, pob, waypoint-tools, zoom).

`Agents/status/monsters.md` records the area-owned scheduler/executor/LOD line.
`Agents/roadmap/monsters.md` has no AI-refactor item to remove; its decision-loop
text remains valid.

The `/ai` command in `gm-commands` remains a LocalExile-Mods follow-up: `/ai` is
already taken there, and that checkout had unrelated uncommitted work on
`feat/maven-beams`. The Core debug API and the local `/aidebug` smoke cover this
stage.


