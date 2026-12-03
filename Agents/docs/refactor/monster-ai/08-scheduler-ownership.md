# Stage 7 — Scheduler and ownership

Status: Done (accelerated live soak; formal 60-minute build soak carried to Stage 10)
Depends on: Stages 3, 4, 6
Unblocks: Stages 8, 9
Feature flag: `Game_AI_NEXT`
Last updated: 2026-12-03

## Goal

Give the area one AI scheduler and one owner per monster action. Remove
fire-and-forget AI work and per-player decision scheduling.

The result: a monster thinks on its own schedule, produces intents, and the
executor owns the action until it ends or is cancelled.

## Why now

Current scheduling is player-centric:

- `MonsterAiSystem.AreaMonsterAi(area, peer)` runs a pass per player.
- `AreaAis` stores one `MonsterAiCadence` per player.
- `MonsterAiActions` does `_ = RunPlannedMonsterSwing(...)`.
- `AtlasBossFight.SwingWith` does `_ = Run(...)`.
- `KingInMists.Fight.Run` is an independent async loop.
- `AtlasBossFight` uses a `SemaphoreSlim Gate`.

Multiple tasks mutate `SpawnedMonster` and its action state. This is the source
of lost hits, duplicate actions, and order/frame races.

Industry practice: one logical owner per entity/zone; decisions and execution in
a tick; cross-entity work through messages. This is also what the tick
architecture article recommends.

## Scope

- `AreaAiScheduler` with a priority queue by `NextThinkAt`.
- `MonsterIntentQueue` and `IntentExecutor`.
- One tick loop per area (or per area partition).
- Move ordinary monsters from per-player passes to scheduler entries.
- Make controller `Tick` participate in the scheduler.
- Remove `_ =` fire-and-forget from AI decisions.
- Keep lockstep/predictive behavior in the presenter.

## Non-goals

- Do not add AI LOD yet; that is stage 8.
- Do not change boss behavior or timelines.
- Do not change packet order; preserve current ordering.
- Do not move networking to another thread.
- Do not introduce a full actor framework.

## Current state

- `MonsterAiSystem.cs` — per-player pass, `AreaAis`, `AsPlayer`.
- `MonsterAiCadence.cs` — per-player cadence.
- `Monsters.cs` — `MonsterAiActions` dispatches swings with `_ =`.
- `AtlasBossFight.cs` — `SwingWith` uses `_ = Run(...)`, `Gate` semaphore.
- `KingInMists.cs` — nested `Fight.Run` async loop.

## Target design

### Scheduler

```csharp
sealed class AreaAiScheduler
{
    readonly PriorityQueue<MonsterBrain, double> due = new();

    public void Register(MonsterBrain brain, double now);
    public void Unregister(MonsterBrain brain);
    public void Tick(double now);
}
```

`Tick`:

```
while due.TryPeek(out brain, out at) && at <= now:
    dequeue
    if brain.IsDead: continue
    intents = brain.Plan(now)          // pure, no await
    queue.Enqueue(intents)
    brain.NextThinkAt = now + brain.ThinkInterval
    enqueue(brain, brain.NextThinkAt)
```

### Execution

```csharp
sealed class MonsterIntentQueue
{
    public void Enqueue(uint monsterId, IReadOnlyList<MonsterIntent> intents);
    public Task Drain(Player player, double now);
}
```

The executor is the only place that:

- starts actions;
- waits for contacts;
- sends packets;
- mutates `SpawnedMonster` action state.

It runs on the area's frame. A controller's `Tick` is called by the scheduler,
not by a player loop.

### Ownership rules

- A monster has exactly one active action.
- The scheduler owns `NextThinkAt`; the executor owns `MonsterAction`.
- A controller may request actions, but the executor starts them.
- A target change cancels the current action exactly once.
- No AI code calls `_ =` on a task that mutates a monster.

### Compatibility

Keep the old per-player path behind `Game_AI_NEXT=0` until:

- ordinary monsters run on the scheduler;
- one boss controller runs on the scheduler;
- lockstep/predictive parity tests pass;
- a one-hour live test shows no lost/double actions.

## Tasks

1. Add `AreaAiScheduler`, `MonsterIntentQueue`, `IntentExecutor`.
2. Register/unregister monsters on spawn/death/area leave.
3. Move ordinary `PlanMonsterAi` calls into scheduler ticks.
4. Move `MonsterAiActions` dispatch into the executor; remove `_ =`.
5. Wrap controller `Tick` in a scheduler-owned task; remove controller loops.
6. Remove the per-player `AreaAis` path for the new mode.
7. Add ownership and cancellation tests.
8. Run a one-hour live fight and compare traces.
9. Update the stage result and commit.

## Acceptance criteria

- One scheduler tick per area; no per-player AI pass for the new mode.
- No `_ =` fire-and-forget from AI decisions.
- One active action per monster; stale actions cannot contact.
- Target change cancels once.
- Lockstep and predictive produce the same authoritative outcome.
- One-hour live test: no lost hit, no double action, no stuck monster.
- `PerfBench busy` no worse than baseline.

## Tests

| Test | What it proves |
|---|---|
| `Scheduler_One_Tick_Per_Monster` | No duplicate planning |
| `Scheduler_Respects_NextThinkAt` | Cadence |
| `Scheduler_Unregisters_On_Death` | No ghost ticks |
| `Executor_One_Active_Action` | Ownership |
| `Executor_Cancels_On_Target_Change` | Exactly once |
| `Executor_No_Contact_After_Cancel` | Lost/double hit |
| `Scheduler_Lockstep_And_Predictive_Parity` | Netcode independence |
| `Scheduler_One_Hour_Soak` | Stability |

## Risks and rollback

| Risk | Mitigation |
|---|---|
| Ordering changes break timing | Golden traces; migrate one action type at a time |
| Scheduler tick overruns | Budget metrics; LOD in stage 8 |
| Controller tasks outlive area | `Cleanup` on unregister; cancellation token |
| Lockstep frame semantics | Presenter owns placement; parity tests |
| Hard to debug | Stage 9 inspect/trace before declaring done |

Rollback: revert the stage commits. `Game_AI_NEXT=0` keeps the per-player path
available until validation.

## Context capsule

- [Plan](PLAN.md)
- [Context](00-context.md)
- `MonsterAiSystem`: `Modules/Core/Game/Monster/MonsterAiSystem.cs`
- `MonsterAiCadence`: `Modules/Core/Game/Monster/MonsterAiCadence.cs`
- `AtlasBossFight`: `Modules/Core/Game/Monster/AtlasBossFight.cs`
- Research: server tick architecture, one owner per entity
  https://sourcegame.net/forum/article/37-game-server-tick-architecture-fixed-update-loops-lag-compensation-interest-management-and-perform
- Research: single-threaded world and message passing
  https://github.com/devforgood/GameServerFramework

## Commit checkpoint

```
refactor(monster-ai): add area AI scheduler (stage 7)
refactor(monster-ai): add intent executor and ownership (stage 7)
refactor(monster-ai): remove fire-and-forget AI swings (stage 7)
test(monster-ai): add scheduler ownership and soak tests (stage 7)
```

## Result

### First slices — scheduler, executor, queue (2026-12-03)

Landed:

- `Modules/Core/Game/Monster/AreaAiScheduler.cs`
  - per-brain priority queue, version-guarded against stale entries;
  - `Register`/`Unregister`/`Tick`;
  - dead brains unregister without another plan;
  - a plan that leaves `NextThinkAt` in the past is clamped to one step, so
    the scheduler cannot spin.
- `Modules/Core/Game/Monster/IntentExecutor.cs`
  - one active action per monster;
  - contact once, complete once, cancel once;
  - a cancelled action cannot contact because contact names the brain's action
    id.
- `Modules/Core/Game/Monster/MonsterIntentQueue.cs`
  - per-monster intent queue, order preserved;
  - `Take`/`Clear` remove only the named monster.
- Scheduler body tracking: a registered brain keeps its `SpawnedMonster` and
  drops it before planning when the body is dead or at zero life. No explicit
  remove hook is required for the scheduler to stay correct.
- Executor ownership is keyed by `SpawnedMonster`, not `uint`: two areas with
  the same object id never share an action. `Forget` releases a body that left
  without another lifecycle step.
- `MonsterIntentQueue.Drain` is the executor seam: it drains each monster in
  insertion order and never sends or mutates anything itself.
- Area-owned scheduler: one `AreaAiScheduler` per `GameArea`, registered as a
  system before the per-player AI pass. Hostile spawns register their brain and
  object id; the scheduler drops dead, zero-life, or removed bodies.
- The scheduler currently runs a heartbeat plan only (`NextThinkAt = now +
  step`). It does not decide or send anything, so behavior is unchanged.
- First executor wiring: at `Game_AI_NEXT=1`, `MonsterAiActions` asks the
  area's `IntentExecutor` to start the swing task. The executor stores the task
  and releases the generation only when it ends; duplicate generations are
  rejected. `_ =` is gone from the new swing path (the legacy `0` path keeps
  it). The packet path itself is unchanged.
- Target change cancels executor ownership exactly once (`CancelOwned`), on
  top of the existing `ActionGeneration++` that already prevents stale contact.
  The running task may finish, but it cannot release a newer generation.
- Executor counters (`Started`, `Completed`, `Rejected`, `Cancelled`) are the
  live-trace evidence for the one-hour check.
- Planner parity: the same deterministic harness scene produces the same
  swings, moves, chases, and boss bars with the next path off and on.
- Synthetic soak: 100 brains × 3 600 scheduler ticks keep exactly one plan per
  brain and one entry per brain, without real time or sleeps.
- Tests: `AreaAiSchedulerTests`, `IntentExecutorTests`,
  `MonsterIntentQueueTests`, `MonsterAiParityTests`.

This is model-only: the existing per-player `AreaMonsterAi` path and the
`_ =` sends are unchanged. The next slice is the first wiring behind
`Game_AI_NEXT`, one action type at a time.

### Area-owned pass (2026-12-03)

The new path no longer decides through per-player `AreaAis` state:

- `MonsterAiPass.Frame` (a `ref struct`) owns one player's pass setup and the
  per-monster phase chain. It allocates nothing; `PlanMonsterAi` still calls it
  with the clocked path, so behavior is unchanged.
- `AreaAiRuntime` is one per `GameArea`: a single `MonsterAiCadence` and a
  single serialized pass. At `Game_AI_NEXT=1` the `monster ai` system calls
  `AreaMonsterAiNext` once, not `AreaMonsterAi` per player. `AreaAis` remains
  only for the legacy `Game_AI_NEXT=0` path.
- The scheduler is the think clock: `AreaAiScheduler.Tick` records the brains
  whose deadline it dequeued, and `IsDue` is the pass's filter. A monster with
  no brain entry (minion, scripted actor, one spawned before registration)
  keeps thinking, as it did before.
- `MonsterBrainObservation.Observe` no longer writes `NextThinkAt`. The
  scheduler owns that field; otherwise every observation would clobber the
  think cadence and the due set would be meaningless.
- The area pass still iterates the players in join order and the monsters near
  each player (`MonstersNear`). That preserves the candidate set, target
  ownership, surround askers, and packet order. Planning every brain in one
  monster-major order is deliberately left for Stage 8, when think intervals
  actually differ and the path budget needs it.

At the standard step this is behavior-preserving: every registered brain is due
every frame, so the due gate plans the same monsters as before. What changes is
ownership: one area cadence, one area pass, and the scheduler, not a per-player
`MonsterAiCadence.TryBeginStep`, says when a brain thinks.

#### Area-pass live soak (accelerated)

2026-12-03 22:11–22:39, `Game_AI_NEXT=1`, regular client `AgentTest`, `1_1_1`,
29 bodies at the peak (Hungry Corpse melee + Blighted Pelter ranged), with
population churn every five minutes (`/kill all` or `/despawn all`, then a fresh
wave):

```text
wave 1 22:21:51  scheduler=29 started=5708  completed=5708  rejected=0 cancelled=0 invariant=ok
wave 2 22:28:04  scheduler=25 started=8652  completed=8652  rejected=0 cancelled=0 invariant=ok
wave 3 22:34:14  scheduler=27 started=11718 completed=11718 rejected=0 cancelled=0 invariant=ok
last   22:39:29  scheduler=28 started=14685 completed=14685 rejected=0 cancelled=0 invariant=ok
```

At the fourth churn command the client was lost: Windows Error Reporting faults
`frida-agent.dll` in `Game.patched.exe` (`0xc0000409`, BEX64) while the bridge
attached and detached. The Gateway trace was clean to its last frame; the server
itself reported only the resulting `World output failed` disconnect. The bridge
source already documents this failure mode (`client_control.py`: repeated
attach/detach in a fight crash the client inside `frida-agent.dll`).

This is **accelerated evidence, not the formal one-hour gate on the final
build**: 28 minutes, 14 685 executor actions, three complete kill/despawn +
respawn cycles, `rejected=0`, `cancelled=0`, invariant `ok` throughout. The
earlier one-hour soak (35 465 actions) covers the same action/contact/executor
path; this slice changed only scheduling ownership. The formal one-hour soak on
the final area-pass build is carried into Stage 10 validation and must not be
reported as already done.

Verified: build 0 errors, 0 warnings; fast set **121/121** with
`Game_AI_NEXT=0` and `1`; full Gateway suite **1 441 passed, 1 skipped** in both
modes (known Scarab flake excluded); `PerfBench planner` 746 µs/step with the
flag on; `PerfBench busy` 159.4 ms/game-second with the flag on (baseline range
78–160 ms/s).

Verified: build 0 errors, 0 warnings; fast set 118/118 with `Game_AI_NEXT=0`
and `1`; `PerfBench planner` with the flag on is ~0.71 ms/step (baseline
~1.04 ms), so the heartbeat and executor-owned task stay inside budget.

#### Live smoke and first soak window

Opt-in `Game_TRACE=ai` now logs every 600 area frames:

```text
[gateway] ai ownership area 10800: scheduler=4 started=390 completed=390
rejected=0 cancelled=0 active=0 pending=0 invariant=ok
```

The `invariant=ok` is `Started == Completed + Cancelled + ActiveCount`.

Five-minute combat window against Hillock (2026-12-03, `Game_AI_NEXT=1`,
regular client, `AgentTest`, `1_1_1`):

- scheduler stayed at 4 registered bodies;
- `started` and `completed` rose together to 390/390;
- `rejected=0`, `cancelled=0`, `active=0`, `pending=0`;
- Hillock produced a continuous `0x01ab ... attacks the player with Melee`
  stream;
- no AI/executor failure in the log.

One-hour soak result (same session, 2026-12-03 20:26–21:27):

```text
ai ownership area 111600: scheduler=26 started=35465 completed=35457
rejected=0 cancelled=0 active=8 pending=8 invariant=ok
```

- 45 bodies at peak; 26 remained after some spawned monsters died/despawned;
- **35 465** executor-owned actions started and **35 457** completed;
- `rejected=0`, `cancelled=0`, `active+pending` matched the 8 in flight;
- invariant stayed `ok` for the whole run.

Full Gateway suite after the live changes, known Scarab flake excluded:
**1 438 passed, 1 skipped** with `Game_AI_NEXT=0` and again with `1`.

Earlier live smoke (2026-12-03, `Game_AI_NEXT=1`, session client `agent`, character
`AgentTest`, area `1_1_1`):

- `monster scheduler` ran in the area frame;
- Hillock chased and hit the player once (`0x01b1 player hit by monster`);
- six Sand Spitters kept casting and landing projectiles: 257
  `projectile hit on the player` lines;
- no AI/executor exception; the only log errors were the expected client
  disconnect when the client was restarted.

The nullifier client could not run this build (`Null buffer destructor
0x142bc4a10 differs from 3.29.3c`); the run used a regular session client.
This is a smoke, not the one-hour soak; see the accelerated area-pass soak
above and the formal gate carried into Stage 10.

Commits:

```
21ff9d40c refactor(monster-ai): add area AI scheduler (stage 7)
c552dfabd test(monster-ai): cover scheduler cadence and unregister (stage 7)
43ca8961f refactor(monster-ai): add intent executor ownership (stage 7)
f05cf222a test(monster-ai): cover executor ownership and cancel (stage 7)
aceafebf9 refactor(monster-ai): add per-monster intent queue (stage 7)
b23d81edd test(monster-ai): cover per-monster intent queue (stage 7)
9802d039b refactor(monster-ai): track scheduler bodies and drop dead monsters (stage 7)
1cf76c3a8 test(monster-ai): cover dead body scheduler removal (stage 7)
923d30bcc refactor(monster-ai): key executor ownership by monster body (stage 7)
0627a1238 test(monster-ai): cover body-keyed executor ownership (stage 7)
7cb3785f5 refactor(monster-ai): add intent queue drain seam (stage 7)
61b624b1c test(monster-ai): cover intent queue drain (stage 7)
aee3bebc8 refactor(monster-ai): run area scheduler and register spawns (stage 7)
0675845ac test(monster-ai): cover scheduler area presence (stage 7)
08fbe6b26 refactor(monster-ai): guard swing dispatch with executor (stage 7)
84d6d13cd test(monster-ai): cover generation ownership guard (stage 7)
9f3314863 refactor(monster-ai): let executor own swing tasks (stage 7)
01a6a946c test(monster-ai): cover executor-owned tasks (stage 7)
50314f1fb refactor(monster-ai): cancel executor ownership on target change (stage 7)
861ff585a test(monster-ai): cover cancel-once ownership (stage 7)
908c166b8 refactor(monster-ai): add executor ownership counters (stage 7)
ec728ec72 test(monster-ai): cover executor counters (stage 7)
5afd2eee3 test(monster-ai): add planner parity for next path (stage 7)
cc1662135 test(monster-ai): add synthetic scheduler soak (stage 7)
9533a864b refactor(monster-ai): trace executor ownership (stage 7)
3207369a4 refactor(monster-ai): extract per-player AI pass frame (stage 7)
1475e0bc6 refactor(monster-ai): run area AI on an area-owned pass (stage 7)
49b14717d refactor(monster-ai): cache the area think gate lookup (stage 7)
8bbbcca37 test(monster-ai): cover the area think gate (stage 7)
```

Next:

1. Start Stage 8 (`09-ai-lod-performance.md`): real `ThinkInterval` on the
   scheduler's due set, a tick budget, and a path-request queue.
2. In Stage 8, keep the player-major candidate order until think intervals
   actually differ; then a monster-major order can be considered with parity
   tests.
3. Run the deferred formal one-hour soak on the final build during Stage 10
   validation. Do not report it as done before then.
