# Stage 8 — AI LOD and performance

Status: Planned
Depends on: Stage 7
Unblocks: Stage 10
Feature flag: `Game_AI_LOD` (default `0` until parity)
Last updated: 2026-12-03

## Goal

Keep AI responsive for engaged monsters while spending less time on distant,
idle, or sleeping ones. Add a pathfinding budget so hundreds of monsters do not
all path on the same frame.

This is simulation LOD, not graphical LOD.

## Why now

After stage 7 the area owns the scheduler, so think intervals can be set per
monster. Before that, cadence is per player and hard to tune.

Current facts:

- `MonsterAiCadence` uses one step per area frame.
- `PlanMonsterAi` scans monsters near the player (`MonstersNear` within
  `WakeZoneCorner + 16`).
- `crowdedPack` staggers chase with `(id % 6) * StepSeconds` — ad hoc.
- `PerfBench planner`: ~1.04 ms per step, 200 monsters, 60 chasing (Release,
  2026-10-30).
- `PerfBench busy`: 78–160 ms per game second (Release).
- Pathfinding has no explicit queue/budget in AI.

Industry practice: movement 20 Hz, target scan 5 Hz, pathfinding 2 Hz, plus
simulation LOD and a pathfinding queue.

## Scope

- `ThinkInterval` policy by state and distance.
- Scheduler budget per tick.
- Pathfinding request queue with a budget and worker(s).
- Priority for engaged/in-combat monsters.
- Metrics: AI time, think count, path requests, queue depth.
- Keep active combat behavior unchanged.

## Non-goals

- Do not change combat formulas or cooldowns.
- Do not introduce ECS.
- Do not lower the cadence for engaged monsters unless tests show no behavior
  change.
- Do not add a new benchmark; extend `PerfBench`.
- Do not tune boss timelines in this stage.

## Current state

- `MonsterAiCadence` — step/repath/attack constants.
- `MonsterAiSystem` — per-player pass (old path).
- `AreaAiScheduler` — new path from stage 7.
- `PlayerWalk` / `ClientPathfinder` — pathfinding calls from movement code.
- `PerfBench` scenarios: `planner`, `busy`, `area`, `single`.

## Target design

### Think interval

```csharp
double ThinkInterval(MonsterBrain brain, double distance) =>
    brain.State switch
    {
        MonsterState.Windup or MonsterState.Recover => 0.00, // driven by action
        MonsterState.Chase => 0.05,
        MonsterState.Alert => 0.10,
        _ when distance < 60 => 0.15,
        _ when distance < 120 => 0.50,
        _ => 1.00,
    };
```

Rules:

- Engaged monsters keep the current effective cadence.
- Idle monsters do not scan every frame.
- A damage event wakes a sleeping monster immediately.
- A boss controller can request a fixed tick interval.

### Scheduler budget

```csharp
sealed class AiTickBudget
{
    public double Milliseconds { get; init; } = 4.0;
    public bool TryConsume(double startedAt);
}
```

If the budget is exceeded:

- finish the current monster;
- defer the rest to the next tick;
- log a budget overrun metric;
- never drop an engaged monster's action.

### Pathfinding queue

```csharp
sealed class PathRequestQueue
{
    public void Enqueue(PathRequest request, PathPriority priority);
    public bool TryDequeue(out PathRequest request);
}
```

- Requests are prioritized by distance to the nearest player and by combat
  state.
- A path result is applied on the area thread.
- A stale request (monster moved/dead) is discarded.

### Sleeping

- A monster outside the wake zone is asleep (already exists).
- A monster with no target and no players nearby is idle and thinks at 1 Hz.
- A damage event promotes it to `Alert` and schedules an immediate think.

## Tasks

1. Add `ThinkInterval` policy and use it in `AreaAiScheduler`.
2. Add `AiTickBudget` and budget metrics.
3. Add `PathRequestQueue` and route AI path requests through it.
4. Add wake-on-damage immediate think.
5. Add priority for engaged monsters.
6. Add `Game_AI_LOD` flag.
7. Measure `PerfBench planner` and `busy` before/after.
8. Add regression tests for active combat parity.
9. Update the stage result and commit.

## Acceptance criteria

- Active combat behavior is unchanged (golden traces).
- 500+ monsters in a busy area stay within the tick budget.
- Distant/idle monsters think less often.
- Path requests are queued and budgeted; no path storm on one frame.
- `PerfBench planner` and `busy` are no worse than baseline; LOD improves at
  scale.
- No new sleeps, realtime delays, or wall-clock reads in AI.

## Tests

| Test | What it proves |
|---|---|
| `LOD_Engaged_Keeps_Fast_Cadence` | No combat regression |
| `LOD_Idle_Thinks_Slower` | LOD works |
| `LOD_Damage_Wakes_Immediately` | Responsiveness |
| `Budget_Defers_And_Does_Not_Drop` | Fairness |
| `PathQueue_Prioritizes_Near_Combat` | Path budget |
| `PathQueue_Discards_Stale` | Correctness |
| `Perf_Planner_No_Worse` | Performance |
| `Perf_Busy_No_Worse` | Performance |

## Risks and rollback

| Risk | Mitigation |
|---|---|
| Delayed reactions | Wake on damage; keep engaged cadence |
| Budget starvation | Priority queue; defer, do not drop |
| Path results applied on wrong thread | Apply on area thread; discard stale |
| Behavior drift | Golden traces; `Game_AI_LOD=0` fallback |
| Metrics noise | Compare several runs; prefer allocation and stable counters |

Rollback: set `Game_AI_LOD=0`; revert the stage commits if needed.

## Context capsule

- [Plan](PLAN.md)
- [Context](00-context.md)
- [Performance](../../dev/performance.md)
- `MonsterAiCadence`: `Modules/Core/Game/Monster/MonsterAiCadence.cs`
- `PerfBench` scenarios: `planner`, `busy`
- Research: server tick architecture, multi-rate updates, AI optimization
  https://sourcegame.net/forum/article/37-game-server-tick-architecture-fixed-update-loops-lag-compensation-interest-management-and-perform
- Research: GameServerFramework think intervals and BT → ECS
  https://github.com/devforgood/GameServerFramework

## Commit checkpoint

```
perf(monster-ai): add think intervals and tick budget (stage 8)
perf(monster-ai): add pathfinding request queue (stage 8)
perf(monster-ai): wake sleeping monsters on damage (stage 8)
test(monster-ai): add LOD and path queue regressions (stage 8)
```

## Result

_To be filled when the stage is complete._
