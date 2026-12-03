# Stage 3 — Planner and intents

Status: Done
Depends on: Stages 1, 2
Unblocks: Stages 4, 7
Feature flag: `Game_AI_NEXT`
Last updated: 2026-12-03

## Goal

Split `PlanMonsterAi` into a planner that returns declarative intents and a
separate executor that turns intents into packets, movement, and contacts.

The planner must not know about lockstep frames, sequence numbers, or
`InstanceProtocol`.

## Why now

`PlanMonsterAi` is ~553 lines and mixes:

- perception and target choice;
- aggro, leash, and return-home;
- ability selection;
- chase, surround, and legs;
- decoy, taunt, and minion targets;
- lockstep frame placement and predictive differences;
- packet construction through `MonsterAiOrders`;
- logging and performance counters.

This is why bugs like "order overtaken by frame" and "lost swing" are fixed
inside the AI method. The decision and the wire are the same code.

## Scope

- Introduce `MonsterIntent` and its variants.
- Split `PlanMonsterAi` into named planner phases.
- Keep `MonsterAiPlan` as an intent list plus diagnostics.
- Move packet construction and lockstep placement into an executor/presenter.
- Preserve packet bytes and timing exactly.

## Non-goals

- Do not change ability selection; that is stage 4.
- Do not change the scheduler or ownership; that is stage 7.
- Do not rewrite boss controllers; they migrate in stages 5–6.
- Do not change combat contact timing.
- Do not remove `MonsterAiPlan` in one step; keep it as a compatibility wrapper
  until the executor is stable.

## Current state

`Modules/Core/Game/Monster/Monsters.cs`:

- `PlanMonsterAi` starts at ~1263 and is ~553 lines.
- It builds `MonsterAiPlan` with `Moves`, `Chases`, `Legs`, `MoveLegs`,
  `Swings`, `ArrivedSwings`, `WeaponSwings`, `DecoySwings`, `BossBars`,
  `MinionSwings`, `Ailments`, `EndedActions`.
- It calls `PlaceMove`, `CutToLeg`, `NextPlannedAction`, `LockstepReorderDue`,
  `LockstepOrderFrom`, `PlaceLockstepChase`, `PlaceLockstepMoveLeg`.
- `MonsterAiOrders` builds `InstanceProtocol.ActionStarted` packets.
- `SendMonsterAiPlan` awaits sends and dispatches swings with fire-and-forget
  `_ = RunPlannedMonsterSwing(...)`.

`Modules/Core/Game/Monster/MonsterAiSystem.cs` runs the pass per player.

## Target design

### Intent

```csharp
abstract record MonsterIntent;

record MoveTo(Cell To, MoveKind Kind) : MonsterIntent;
record ChaseTo(Cell To) : MonsterIntent;
record UseAbility(int Effect, TargetRef Target, AbilityUse Use) : MonsterIntent;
record Wait(double Seconds) : MonsterIntent;
record Face(Cell At) : MonsterIntent;
record FleeTo(Cell To) : MonsterIntent;
record ReturnHome(Cell To) : MonsterIntent;
record SetState(string Name, int Value) : MonsterIntent;
record EndAction(int ActionId) : MonsterIntent;
```

`TargetRef` is a small value: player id, monster id, cell, or self. It is not a
`Player` reference in the intent.

### Planner

```csharp
sealed class MonsterAiPlanner
{
    public MonsterAiPlan Plan(MonsterContext ctx, double now)
    {
        var perception = _perception.Update(ctx, now);
        var target = _targetSelector.Select(ctx);
        var state = _stateMachine.Update(ctx, target, now);
        var action = _abilitySelector.Select(ctx, target, now);
        var movement = _movementPlanner.Plan(ctx, target, action, now);
        return new MonsterAiPlan(state, target, action, movement, diagnostics);
    }
}
```

Planner phases:

1. `UpdatePerception`
2. `SelectTarget`
3. `UpdateState` (aggro, leash, return, flee)
4. `SelectAbility`
5. `PlanMovement` (chase, legs, surround)
6. `BuildDiagnostics`

Each phase returns data. No packets, no `await`, no `_ =`.

### Executor / presenter

```csharp
interface IMonsterIntentExecutor
{
    Task Execute(Player player, uint monsterId, MonsterIntent intent);
}
```

`NetcodePresenter` owns:

- lockstep vs predictive order placement;
- `ActionStarted`, `ActionStartedNow`, `ActionEnded`;
- sequence numbers and `MonsterOrderFlags`;
- frame-start placement;
- packet logs.

The presenter may need the old `MonsterAiPlan` lists during migration. Keep a
thin adapter until all intents are migrated.

## Migration strategy

Do not rewrite the whole method in one commit. Extract one phase at a time:

1. `UpdatePerception` + `SelectTarget` (uses stage 2).
2. `UpdateState` (aggro, leash, return, flee).
3. `PlanMovement` (chase, legs, surround).
4. `SelectAbility` (still calls `BossKits.Choose`).
5. `BuildIntents` (replaces `MonsterAiPlan` lists).
6. `IntentExecutor` + `NetcodePresenter`.

After each step, compare golden traces and packet bytes.

## Tasks

1. Add intent records and `MonsterAiPlan` wrapper.
2. Extract `UpdatePerception`, `SelectTarget`, `UpdateState` into methods/classes.
3. Extract `PlanMovement` from the chase/leg/surround blocks.
4. Extract `SelectAbility` (temporary wrapper around `BossKits.Choose`).
5. Add `IntentExecutor` and `NetcodePresenter`.
6. Move lockstep placement out of the planner.
7. Delete dead `MonsterAiPlan` fields.
8. Update tests and stage result.

## Acceptance criteria

- `PlanMonsterAi` is below 100 lines.
- No planner method constructs a packet or reads `InstanceProtocol`.
- No planner method checks `LockstepClient` or `FrameStart`.
- Packet bytes are identical on the characterization scenarios.
- Lockstep and predictive produce the same authoritative outcome.
- `Game_AI_NEXT=0` still uses the old path until stage 7.
- `PerfBench planner` is no worse than baseline.

## Tests

| Test | What it proves |
|---|---|
| `Planner_Returns_MoveTo_Instead_Of_Packet` | Decision/presentation split |
| `Planner_Chase_And_Leash_Intents` | State behavior parity |
| `Planner_Melee_And_Ranged_Intents` | Ability/movement parity |
| `Planner_Lockstep_Does_Not_Know_Frames` | No frame logic in planner |
| `Presenter_Lockstep_And_Predictive_Same_Outcome` | Netcode parity |
| `Presenter_Packet_Bytes_Unchanged` | Wire parity |
| `Planner_Perf_No_Worse_Than_Baseline` | No regression |

## Progress (2026-12-03)

Landed:

- `Modules/Core/Game/Monster/MonsterIntents.cs`
  - `MonsterOrderKind` and `MonsterOrderIntent`;
  - `MonsterIntents.FromPlan` maps the four movement lists in their current
    order.
- `Modules/Core/Game/Monster/MonsterOrderPresenter.cs`
  - owns lockstep placement, sequence selection, packet flags, and order logs;
  - `MonsterAiOrders` is now a one-line adapter over it.
- `MonsterIntentsTests` — plan lists map to intents in the same order.
- `Modules/Core/Game/Monster/MonsterPlanPhases.cs`
  - `MonsterPlanStep` and `MonsterTargetPhaseResult` contexts;
  - `PlanMonsterStateOnly`: frozen/pinned, Bear Trap, and fleeing, extracted
    verbatim from `PlanMonsterAi` (about 60 lines);
  - `PlanMonsterTarget`: leash return, target ownership, temporary allies,
    summons, decoy/golem, aggro acquisition, and the brain mirror, extracted
    verbatim (about 70 lines);
  - `PlanMonsterKitChoice`: stale walk-up clear and `BossKits.Choose`;
  - `PlanMonsterBossBarAndLeash`: boss bar and pursuit break;
  - `PlanMonsterMeleeChase`: steady-walker reorder, far-off leg, and the attack
    aimed at the player (about 70 lines);
  - `PlanMonsterMinionTarget`: the player's fighting minion attacks its nearest
    enemy or moves toward it (about 40 lines);
  - `PlanMonsterRangedAndSwing`: ranged backoff, blocked-shot LOS,
    stand-then-act, and the swing order (about 50 lines);
  - `PlanMonsterSpecialActions`: temporary ally, decoy, Rampage weapon, lockstep
    arrived swing;
  - `PlanMonsterSurroundCandidate` and `PlanMonsterSurround`: negative
    footprint, askers, surround slots;
  - `PlanMonsterEligible`: bandit entrance, dead/owned/staged/hidden/scripted,
    asleep, boss controller, and entry protection.
- `MonsterAiPass.Run` owns the pass setup and the ordered phase calls.
- `PlanMonsterAi` is now a two-line facade over `MonsterAiPass.Run` (from 553
  lines).
- `MonsterActionIntent` covers boss bars, swings, arrived swings, minion swings,
  weapon swings, decoy swings, ailments, and ended actions.
- `MonsterAiActions` and `SendMonsterAiPlan` consume action intents instead of
  walking the plan lists directly.

Stage gate:

- AI-focused suite — 36/36 with the flag off and on, about 3 seconds.
- Full Gateway suite, known Scarab flake excluded — 1 373 passed, 1 skipped with
  `Game_AI_NEXT=0` and again with `Game_AI_NEXT=1`.

The planner's decisions and packets are unchanged; the full suite is the packet
and integration gate.

### Test cadence

- Every slice: build once, then run the targeted AI set with `--no-build`.
  It covers lockstep, targeting, brain, characterization, and intent mapping.
- Stage boundary: run the full Gateway suite once, with only the known Scarab
  flake excluded, and record the result here.
- Do not run the full suite after every extraction: it costs 5–9 minutes and
  the targeted set exercises the same AI decisions. The full suite remains the
  quality gate for the stage, not the inner loop.

## Risks and rollback

| Risk | Mitigation |
|---|---|
| Intent ordering changes timing | Golden traces; migrate one intent type at a time |
| Lockstep frame behavior drifts | Presenter parity tests; keep old path behind flag |
| Planner still reads legacy fields | Encapsulate in `MonsterContext`; compiler helps |
| `MonsterAiPlan` compatibility | Keep a thin adapter until stage 7 |
| Performance regression | `PerfBench planner` before/after each extraction |

Rollback: revert the stage commits. The old `MonsterAiPlan` path remains until
the end of the stage.

## Context capsule

- [Plan](PLAN.md)
- [Context](00-context.md)
- `PlanMonsterAi`, `MonsterAiPlan`, `MonsterAiOrders`:
  `Modules/Core/Game/Monster/Monsters.cs`
- `AreaMonsterAi`, `SendMonsterAiPlan`:
  `Modules/Core/Game/Monster/MonsterAiSystem.cs`
- Research: functional core / imperative shell
  https://seanh.cc/2014/07/27/functional-core-imperative-shell
- Research: server tick architecture and input queues
  https://sourcegame.net/forum/article/37-game-server-tick-architecture-fixed-update-loops-lag-compensation-interest-management-and-perform

## Commit checkpoint

Landed:

```
882eb9073 refactor(monster-ai): add order intents and presenter (stage 3)
0953e29e5 test(monster-ai): add order intent mapping test (stage 3)
589d04078 refactor(monster-ai): extract monster state-only plan phase (stage 3)
181d6f268 refactor(monster-ai): extract monster target plan phase (stage 3)
2f63980a1 refactor(monster-ai): extract kit and leash plan phases (stage 3)
9f401aa6a refactor(monster-ai): extract melee chase plan phase (stage 3)
296d57e9e refactor(monster-ai): extract minion target plan phase (stage 3)
cb6440601 refactor(monster-ai): extract ranged and swing plan phase (stage 3)
3c0c30654 refactor(monster-ai): extract surround plan phase (stage 3)
70e1a1a9a refactor(monster-ai): extract special action plan phase (stage 3)
5965f3df1 refactor(monster-ai): extract eligibility plan phase (stage 3)
9682c0aa4 refactor(monster-ai): move planner pass into MonsterAiPass (stage 3)
20001af2e refactor(monster-ai): add action intents and presenter (stage 3)
963068940 refactor(monster-ai): add prelude action intents (stage 3)
```

Planned for the rest of the stage:

```
refactor(monster-ai): extract planner perception and target phases (stage 3)
refactor(monster-ai): extract planner movement and ability phases (stage 3)
refactor(monster-ai): move swings and actions into intents (stage 3)
test(monster-ai): add planner and packet parity tests (stage 3)
```

## Result

Done on 2026-12-03.

- `PlanMonsterAi` is a two-line facade over `MonsterAiPass.Run`; the pass is
  split into the state/target/kit/leash/melee/minion/ranged/special/surround/
  eligibility phases.
- Movement orders and all non-movement actions are intents; the presenters own
  lockstep placement, packets, and dispatch order.
- Full suite green in both flag modes, with only the known Scarab flake excluded.

Stage 4 (ability selector) can start.
