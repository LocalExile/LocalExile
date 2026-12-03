# Monster AI refactor — main plan

Status: Active
Branch: `ai`
Started: 2026-12-03
Last updated: 2026-12-03

This is the high-level plan. It deliberately stays short. Each stage has a
detailed file with evidence, design, tasks, acceptance criteria, and links.

For the lossless current-state hand-off, read
[`CONTEXT-SNAPSHOT.md`](CONTEXT-SNAPSHOT.md).

## Why

Monster AI works, but it is split across several unrelated mechanisms:

- `PlanMonsterAi` in `Monsters.cs` decides almost everything in one 553-line
  method.
- `BossKits.ChooseCore` selects abilities with a hand-tuned heuristic.
- `AtlasBossFight` and ~44 `Tick/Run/Step` controllers implement bosses as
  bespoke C# programs.
- `KingInMists.Fight` is a 1 852-line nested controller.
- `MonsterCombos`, `MonsterKitHooks`, and `MonsterStates` add more extension
  points.
- AI decisions know about lockstep frames, sequence numbers, and packets.

The result is duplication, hidden state, race-prone execution, and expensive
boss work. Adding a boss or changing a behavior means choosing one of five
mechanisms and editing core spawn code.

The refactor replaces that with one model:

```
Perception -> Blackboard -> State machine + Utility selector -> Intent -> Executor
```

and, for bosses:

```
BossEncounter -> PhaseController + Timeline + ArenaDirector
```

## Principles

1. **Small steps, always shippable.** Every stage preserves behavior and keeps
   the old path available until the new path is proven.
2. **Characterization first.** Freeze existing behavior with tests and golden
   traces before moving code.
3. **One owner per decision.** A monster (or an area) owns its state and think
   schedule. No fire-and-forget mutation from AI code.
4. **Decisions are pure.** `Think` returns intents. It does not send packets,
   wait, or mutate the world.
5. **Data over branches.** Abilities and encounter phases are described by
   records/tables, not by a new `if` per boss.
6. **Stay inside the module.** No new assembly, no Gateway game rules. `Game`
   remains the public facade for mods.
7. **Hot reload and binary compatibility are tests.** If a change breaks either,
   the stage is not done.
8. **No big-bang.** Do not rewrite all bosses at once. Migrate one at a time,
   starting with the one closest to the target design.

## Stages

| # | Stage | Outcome | Depends on | Doc |
|---|---|---|---|---|
| 0 | Safety net | Harness, baseline metrics, golden traces, feature flag | — | [`01-safety-net.md`](01-safety-net.md) |
| 1 | Blackboard and state | One explicit AI state and action lifecycle | 0 | [`02-blackboard-state.md`](02-blackboard-state.md) |
| 2 | Perception and targeting | One perception and target-selection path | 1 | [`03-perception-targeting.md`](03-perception-targeting.md) |
| 3 | Planner and intents | Decisions separated from packets and frames | 1, 2 | [`04-planner-intents.md`](04-planner-intents.md) |
| 4 | Ability selector | Utility/data-driven ability choice | 3 | [`05-ability-selector.md`](05-ability-selector.md) |
| 5 | Controller registry | Bosses behind one interface and registry | 1, 3 | [`06-controller-registry.md`](06-controller-registry.md) |
| 6 | Phases and timeline | Shared phase/timeline model; one boss migrated | 5 | [`07-phases-timeline.md`](07-phases-timeline.md) |
| 7 | Scheduler and ownership | Area-owned scheduler; no fire-and-forget | 3, 4, 6 | [`08-scheduler-ownership.md`](08-scheduler-ownership.md) |
| 8 | AI LOD and performance | Think intervals, pathfinding budget | 7 | [`09-ai-lod-performance.md`](09-ai-lod-performance.md) |
| 9 | Debug and tests | Inspect, trace, replay, deterministic tests | 7 | [`10-debug-tests.md`](10-debug-tests.md) |
| 10 | Cleanup and validation | Legacy removed; docs, status, performance updated | all | [`11-cleanup-validation.md`](11-cleanup-validation.md) |

## Dependency graph

```
0 Safety net
    |
1 Blackboard/state
   / \
  2   3 Planner/intents
  |    / \
  |   4   5 Registry
  |   |    |
  |   |   6 Phases/timeline
  |   |    |
  +---+---+--> 7 Scheduler/ownership
                 |        \
                8 LOD     9 Debug/tests
                 \        /
                 10 Cleanup/validation
```

Stage 9 can start as soon as stage 7 gives stable intents. It does not need to
wait for LOD.

## Stage contract

Every stage file contains the same sections:

- Goal and why now
- Scope and non-goals
- Current state with file/line evidence
- Target design (code sketch)
- Tasks in order
- Acceptance criteria
- Tests
- Risks and rollback
- Context capsule (links and short summaries)
- Commit checkpoint

A stage is done only when:

1. Its acceptance criteria are met.
2. Its tests pass.
3. The old path is either removed or behind a flag.
4. The stage file is updated with the result.
5. The status table in `README.md` is updated.
6. The work is committed with the stage number.

## Commit and rollback protocol

- Documents: one stage per commit, `docs(refactor): ...`.
- Code: one coherent change per commit, `refactor(monster-ai): ... (stage N)`.
- Tests: `test(monster-ai): ... (stage N)`.
- Do not mix formatting, renames, and behavior in one commit.
- Revert a stage with `git revert <sha>` in reverse order.
- Keep the old implementation selectable until the new one passes. The feature
  flag name is declared in each stage file.

Suggested runtime flag family:

```
Game_AI_NEXT=0|1          # new planner/scheduler
Game_AI_TRACE=...         # structured AI trace
Game_AI_LOD=0|1           # new think intervals
```

Flags are temporary. Remove them in stage 10 after validation.

## Success metrics

Current baseline is recorded in [`00-context.md`](00-context.md).

Target outcomes:

- `PlanMonsterAi` below 100 lines.
- No AI decision method above 200 lines.
- One place for target selection.
- One place for ability selection.
- One controller interface for bosses.
- No `_ =` fire-and-forget from AI decisions.
- No boss list in `SpawnPackMonster`.
- `PerfBench planner` and `busy` no worse than baseline; better with LOD.
- A historical AI bug reproducible by a deterministic test.
- A new boss can be added without editing `Monsters.cs`.

## Context links

Project docs:

- Module and league rules: [`../../dev/modules.md`](../../dev/modules.md)
- Performance and hot paths: [`../../dev/performance.md`](../../dev/performance.md)
- Live testing: [`../../dev/live-testing.md`](../../dev/live-testing.md)
- Review checklist: [`../../dev/review-checklist.md`](../../dev/review-checklist.md)

Research and prior analysis:

- [Boss design and server AI research summary](00-context.md#research-summary)
- [Current architecture map](00-context.md#current-architecture-map)
- [Baseline metrics](00-context.md#baseline-metrics)

External sources:

- GamesRadar, *How to build a better boss fight*:
  https://www.gamesradar.com/boss-dissecting-mmo-boss-encounters/
- Game Developer, *Designing for Difficulty: Readability in ARPGs*:
  https://www.gamedeveloper.com/game-platforms/designing-for-difficulty-readability-in-arpgs
- Game Design Path, *How to Design a Boss Fight*:
  https://gamedesignpath.com/blog/how-to-design-a-boss-fight
- SUPERJUMP, *How Boss Design Has Evolved*:
  https://medium.com/super-jump/how-boss-design-has-evolved-50929f22af89
- FFXIV forum, *Where is the AI?* (monitoring program and gambit algorithms):
  https://forum.square-enix.com/ffxiv/showthread.php?p=1894024
- SapphireServer PR #997, timeline implementation:
  https://github.com/SapphireServer/Sapphire/pull/997
- SourceGame.Net, *Game Server Tick Architecture*:
  https://sourcegame.net/forum/article/37-game-server-tick-architecture-fixed-update-loops-lag-compensation-interest-management-and-perform
- behaviortrees.com, *Behavior Trees vs GOAP vs Utility AI*:
  https://behaviortrees.com/learn/behavior-trees-vs-goap-vs-utility-ai
- GameServerFramework README (BT → ECS, boss profile, debug viewer):
  https://github.com/devforgood/GameServerFramework

## Non-goals

- Full ECS rewrite.
- GOAP for bosses.
- Moving game rules into the Gateway framework.
- Breaking the mod API or hot reload.
- New JSON data files outside the existing `data/`/SQL pipeline.
- Rewriting combat damage, projectiles, or networking in this plan.

## First action

Start with [`01-safety-net.md`](01-safety-net.md). Do not write production AI
code before the safety net exists.
