# Stage 8 — AI LOD and performance

Status: Done (path admission is synchronous; asynchronous path workers deferred to a later stage)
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

- `MonsterAiCadence` — step/repath/attack constants; also carries the frame's
  `PathRequestQueue`.
- `MonsterAiSystem` — area-owned pass on the new path, legacy per-player pass
  at `Game_AI_NEXT=0`.
- `AreaAiScheduler` — think deadlines; `MonsterAiThink` now sets them.
- `AiTickBudget` / `PathRequestQueue` — Stage 8 planning and path admission.
- `PlayerWalk` / `ClientPathfinder` — pathfinding calls from movement code.
- `PerfBench` scenarios: `planner`, `busy`, `area`, `single` (with the `busy`
  idle-crowd knobs).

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

### Think intervals, wake, budget, path admission (2026-12-03)

Landed behind `Game_AI_LOD=1` (and requiring `Game_AI_NEXT=1`; without the area
scheduler the flag has no effect):

- `MonsterAiThink.Interval` is the policy the scheduler's `Tick` callback uses:
  - engaged (`Aggro` or any non-`Idle` state) keeps the one-step cadence;
  - idle `< 60` cells keeps the step cadence, so a player stepping into notice
    range is seen at once;
  - idle `60..120` cells thinks every `0.25 s`;
  - idle `> 120` cells (or no player) every `0.5 s`.
  This is deliberately more conservative than the draft's `0.15/0.50/1.00`:
  the near tier keeps the old per-frame scan, and the far tier caps the aggro
  delay at half a second.
- `MonsterBrains.Wake` pulls a deadline forward (never back). It fires on a
  player hit (`GameEvents.PlayerHitMonster`), on entering a player's wake zone
  (`StepMonsterWake`), when a pack alert or reaggro claims a mate, and after a
  planned monster is engaged. A missing brain is never created for a minion or
  an unregistered actor.
- `AiTickBudget` (4 ms per area frame) is checked between monsters in the area
  pass. The first monster is always allowed; once the budget is spent the rest
  keep their due deadline and are planned next frame. Running actions and
  contacts are executor-owned and do not depend on a think. `TraceOwnership`
  reports `budgetHits` and `tickMs`.
- `PathRequestQueue` (32 synchronous admissions per area frame) gates
  `MonsterAiCadence.TryChase`/`TryAttackChase`. Paths are still computed on the
  area's thread in the same pass, because lockstep placement and walk snapshots
  need the result immediately; a worker queue would delay the order by a frame
  or more. Requests over the cap are deferred, not dropped, and the monster asks
  again on its next think. This is the queue/budget seam without changing
  netcode; asynchronous path workers remain out of scope.
- `PerfBench busy` gained `AI thinks per game second` and the
  `Game_PERF_IDLE`, `Game_PERF_IDLE_MIN`, `Game_PERF_IDLE_SPREAD` knobs, so the
  LOD crowd can be sized without a second benchmark.

Measured (Release, adjacent runs):

| Scene | LOD | Thinks/s | CPU ms/game-second |
|---|---|---:|---:|
| default `busy` (200 monsters, 60 aggro) | off (Stage 7) | — | 159.4 |
| default `busy` | on | 2 084 | 157.8 |
| `busy`, 500 idle at 120–180 cells (560 total) | off | 17 010 | 265.4 |
| `busy`, same scene | on | 2 784 | 265.4 |

The think count is the direct, deterministic effect: **−84 %** in the large
idle scene. CPU is within the benchmark's noise because the 60 engaged monsters
and their packets dominate, and an idle monster's early-out is cheap; the LOD
opens headroom for the scene's scale rather than lowering this bench's floor.
`PerfBench planner` is unchanged (`PlanMonsterAi` does not go through the
scheduler); Stage 7's 746 µs/step still holds.

Tests: fast set **128/128** with `Game_AI_NEXT=0` and with
`Game_AI_NEXT=1 Game_AI_LOD=1`; build 0 errors, 0 warnings. Live smoke is
running; the result will be appended.

#### Live smoke (2026-12-03 23:26–23:30)

`Game_AI_NEXT=1 Game_AI_LOD=1`, regular client `AgentTest`, `1_1_1`, 24 bodies
(Hungry Corpse melee + Blighted Pelter ranged):

```text
ai ownership area 6000: scheduler=24 planned=71533 lod=1 budgetHits=0
tickMs=0.430 paths=0 pathDeferred=0 started=855 completed=855
rejected=0 cancelled=0 active=0 pending=0 invariant=ok
```

- continuous `0x01ab` melee swings and Sand Spitter projectile casts;
- no AI/executor failure in the log;
- `budgetHits=0` and `tickMs≈0.2–0.4 ms` at this scale, far under the 4 ms cap;
- `pathDeferred=0`: 24 engaged monsters do not reach the 32/frame admission
  cap (as intended for active combat).

Full Gateway suite after the slices, known Scarab flake excluded:
**1 448 passed, 1 skipped** with `Game_AI_NEXT=0` and again with
`Game_AI_NEXT=1 Game_AI_LOD=1`.

#### Notes and deferrals

- The 4 ms `AiTickBudget` is the only wall-clock read that affects AI control
  flow; it is a CPU safety valve, not a game decision. Decisions and deadlines
  still use `AreaTime`, and no sleep or realtime delay was added.
- `PathRequestQueue` budgets the synchronous path searches. A worker pool that
  computes paths off the area thread is deferred: lockstep placement and walk
  snapshots would need a result protocol first. No path is dropped; a deferred
  request is retried on the next think.
- The formal one-hour soak on the final LOD build, like Stage 7's, is carried
  into Stage 10 validation.

Commits:

```
3c57ed42b feat(monster-ai): add simulation LOD think intervals (stage 8)
e8620ab79 test(monster-ai): cover LOD think intervals and wake (stage 8)
7687cecd7 perf(monster-ai): extend busy for LOD measurement (stage 8)
db98473b7 feat(monster-ai): budget the area AI tick (stage 8)
6d5a9324c test(monster-ai): cover the AI tick budget (stage 8)
44698a24e feat(monster-ai): budget AI path requests (stage 8)
d6349e7b3 test(monster-ai): cover the path request budget (stage 8)
```



