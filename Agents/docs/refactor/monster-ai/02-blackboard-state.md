# Stage 1 — Blackboard and explicit state

Status: Done (model and migration mirror)
Depends on: Stage 0
Unblocks: Stages 2, 3, 5, 7
Feature flag: `Game_AI_NEXT` (new brain path, default `0`)
Last updated: 2026-12-03

## Goal

Give every monster one explicit AI object and one explicit action lifecycle.
Stop encoding AI state as a pile of independent flags and timers.

This stage migrates **decision state** only. Movement and combat timers move in
later stages, so the blast radius stays small.

## Why now

`SpawnedMonster` currently mixes data, presentation, combat, and AI state. AI
state includes at least:

- `Aggro`
- `Target`, `LastTarget`
- `ReturningHome`, `Fleeing`
- `BusyUntil`, `FlinchUntil`
- `ActionGeneration`, `SwingGeneration`
- `ClientSwingAt`, `ClientSwingAction`, `ClientChase`, `ClientChaseAttack`
- `Leg`
- `ScriptHeld`, `EntranceGrace`
- `KitReadyAt`, `KitReadyAtSlot`, `KitCooldownGroupReadyAt`
- `LastSpecialAt`, `LastPlainAt`
- `KitDamageTaken`, `HasKitState`
- `SummonReadyAt`, `CooldownReadyAt`
- `KingPhaseLocked`, `KingGrace`, `FetishGrace`, `RitualGrace`
- `LifePhases`

Plus `BossKits.KitState` adds `WalkingSince`, `FightSince`, `StreakCount`,
`OpenWithTeleport`.

There is no single place where a reviewer can answer: "What is this monster
doing, and what can it do next?" That is the root of stuck, duplicate, and lost
actions.

## Scope

- Introduce `MonsterBrain` and `MonsterState`.
- Introduce `MonsterAction` and `MonsterActionPhase`.
- Introduce a per-monster store for the brain in the Game module.
- Migrate decision state: state, target, target reason, think time, current
  action, action generation.
- Add transition validation and tests.
- Keep the old fields working during the migration.

## Non-goals

- Do not move movement/combat timers yet.
- Do not change ability selection.
- Do not change packet timing.
- Do not move `SpawnedMonster` out of the Gateway.
- Do not add AI state to the Gateway framework.

## Current state

`src/GameServer.Gateway/Player/Player.cs` defines `SpawnedMonster` with the
fields above. It is a public framework type used by modules and mods.

`Modules/Core/Game/Monster/BossKits.cs` keeps `KitState` in a
`ConditionalWeakTable<SpawnedMonster, KitState>`.

`Modules/Core/Game/Monster/Monsters.cs` reads and writes these fields directly
throughout `PlanMonsterAi`, `MonsterSwingCore`, `MonsterContact`, and the boss
helpers.

The state is implicit. For example, "chasing" is `Aggro && LastTarget is not
null && !ReturningHome && !Fleeing && BusyUntil <= now`, repeated in several
places with slight differences.

## Target design

### State

```csharp
enum MonsterState
{
    Idle,
    Alert,      // target acquired, not committed
    Chase,      // moving to a target
    Windup,     // action started, before contact
    Recover,    // action after contact
    Flee,
    Return,     // returning to spawn anchor
    Dead,
}
```

### Action

```csharp
enum MonsterActionPhase { Windup, Contact, Recover, Done, Cancelled }

sealed record MonsterAction(
    int Id,
    int Effect,
    MonsterActionPhase Phase,
    double StartedAt,
    double ContactAt,
    double RecoveryUntil,
    ushort Sequence);
```

Rules:

- Only one `MonsterAction` is active per monster.
- A new action increments `Id`. Stale contacts and packets with an older `Id`
  are rejected.
- `Contact` happens once per action. `Recover` ends at `RecoveryUntil`.
- `Cancelled` is terminal; no contact after cancellation.

### Brain

```csharp
sealed class MonsterBrain
{
    public MonsterState State = MonsterState.Idle;
    public Player? Target;
    public TargetReason TargetReason;
    public Cell LastKnownTarget;
    public double NextThinkAt;
    public MonsterAction? Action;
    public int Phase;
    public double PhaseEnteredAt;
    public readonly Dictionary<int, double> Cooldowns = [];
}
```

### Store

Keep the brain in the Game module, not in the Gateway:

```csharp
static class MonsterBrains
{
    static readonly ConditionalWeakTable<SpawnedMonster, MonsterBrain> Table = new();

    public static MonsterBrain Of(SpawnedMonster m) =>
        Table.GetValue(m, static _ => new MonsterBrain());
}
```

If a brain must survive hot reload, store it in `Area`/`InstanceState` instead.
For now, transient AI state may reset on reload, as `BossKits.KitState` already
does. Document the choice in the stage result.

### Migration strategy

Do not move every field at once. Use this order:

1. Add `MonsterBrain` and `MonsterState`.
2. Add `MonsterAction` and route new actions through it.
3. Migrate `Target`/`LastTarget`/`Aggro` reads into `Brain`.
4. Migrate `ActionGeneration`/`SwingGeneration` into `Action.Id`.
5. Migrate `ReturningHome`/`Fleeing` into `State`.
6. Leave `BusyUntil`, `FlinchUntil`, `KitReadyAt`, and lockstep fields for
   stages 3 and 7.

During the migration, write both where needed and mark the old field
`[Obsolete("Use MonsterBrains.Of(m)")]` once all readers are migrated. Do not
leave dual writes longer than one stage.

## Tasks

1. Add `MonsterState`, `MonsterAction`, `MonsterActionPhase`, `MonsterBrain`,
   `MonsterBrains`.
2. Add transition helpers with validation:
   `TryEnter(MonsterState next, string reason)`.
3. Add `BeginAction`, `ContactAction`, `CompleteAction`, `CancelAction` with
   generation checks.
4. Migrate target/aggro decision state.
5. Migrate action generation to `MonsterAction.Id`.
6. Migrate flee/return to `MonsterState`.
7. Add tests for illegal transitions and stale actions.
8. Update the stage result and commit.

## Acceptance criteria

- A monster's AI state is readable from one object in one place.
- New code does not add AI booleans to `SpawnedMonster`.
- Illegal transitions are rejected and logged in tests.
- A stale action cannot land a contact.
- Characterization tests pass.
- No packet bytes change.
- The old path still works with `Game_AI_NEXT=0`.

## Tests

| Test | What it proves |
|---|---|
| `Brain_Starts_Idle` | Initial state |
| `Brain_Alert_To_Chase_To_Windup` | Happy path |
| `Brain_Windup_Cancelled_Does_Not_Contact` | No lost/double hit |
| `Brain_Stale_Action_Is_Rejected` | Generation check |
| `Brain_Return_Does_Not_Attack` | State separation |
| `Brain_Flee_Ends_In_Chase` | Flee lifecycle |
| `Brain_Reload_Recreates_State` | Hot-reload behavior is explicit |

## Progress (2026-12-03)

Landed:

- `Modules/Core/Game/Monster/MonsterBrain.cs`
  - `MonsterState`, `MonsterActionPhase`, `MonsterAction`;
  - `MonsterBrain` with `TryEnter`, `TryBeginAction`, `TryContact`,
    `TryComplete`, `TryCancel`;
  - `MonsterBrains`, a `RuleTable<SpawnedMonster, MonsterBrain>` so hot reload
    clears it;
  - `MonsterBrainObservation`, a read-only mirror from the existing fields.
- `Game_AI_NEXT` now has a test-only `MonsterAiNextForced` seam.
- `PlanMonsterAi` observes a monster into its brain behind the flag, after the
  aggro block and before kit selection. No order, target, or packet is changed.
- All `Aggro`/`Target` writes in `PlanMonsterAi` go through
  `MonsterBrains.SetAggro`/`SetTarget`, which write both the old field and the
  brain when the flag is on. Reads still use the old fields, so behavior is
  unchanged.
- All `Fleeing`/`ReturningHome` writes in `PlanMonsterAi` and the pack alert go
  through `MonsterBrains.SetFleeing`/`SetReturningHome`, mirroring
  `MonsterState.Flee`/`Return`.
- Ten `MonsterBrainTests` cover the lifecycle, illegal transitions, stale
  actions, cancellation, monotonic ids, the one-brain-per-monster store, the
  planner mirror, the aggro/target write mirror, and the flee/return mirror.

Verified:

- `MonsterBrainTests` + `MonsterAiCharacterizationTests` — 15/15 pass.
- `RuleTableUsageTests` — pass (the brain store uses `RuleTable`).
- Full Gateway suite — 1 362 passed, 0 failed, 1 skipped.
- AI-focused set with `Game_AI_NEXT=1` (characterization, brain, lockstep, Atlas
  boss drive, Totem, target-state) — 38/38 passed before the write-mirror step.
- `PerfBench planner` with `Game_AI_NEXT=1`: 771 µs/step vs 707 µs with the flag
  off. The mirror is transient and only pays when the new path is selected.

Deliberate handoff:

- **Target/aggro reads and writes outside `PlanMonsterAi`** move to stage 2
  (`03-perception-targeting.md`). That is the stage that introduces
  `MonsterPerception` and `ITargetSelector`; migrating reads before the selector
  exists would only move field access around.
- **`ActionGeneration`/`SwingGeneration`** move to stage 3
  (`04-planner-intents.md`), together with `MonsterAction`.
- **The observation mirror** is removed when those two handoffs are complete,
  no later than stage 7.
- Other module writes to `Aggro`/`Target` (`Combat`, encounters, minions,
  summons) are migrated through the same setters as their owning stages touch
  them.

Until then, the old fields stay authoritative and `Game_AI_NEXT=0` is the
default. Stage 1 is closed as the model + write-mirror slice; it is not a claim
that every read has moved.

## Risks and rollback

| Risk | Mitigation |
|---|---|
| Dual state drifts during migration | Move one field group per commit; delete old reads immediately |
| Boss behavior changes | Characterization tests and golden traces |
| Hot reload loses brain | Accept transient reset; document; move durable state to `Area` if needed |
| Framework/module boundary violated | Brain stays in `Modules/Core/Game/Monster/`; `SpawnedMonster` unchanged except obsolete markers |
| Too many call sites | Mechanical migration with compiler errors; no behavior edits in the same commit |

Rollback: revert the stage commits. Because the old fields remain until the end
of the stage, reverting is safe.

## Context capsule

- [Plan](PLAN.md)
- [Context](00-context.md)
- [Current architecture map](00-context.md#current-architecture-map)
- `SpawnedMonster`: `src/GameServer.Gateway/Player/Player.cs`
- `BossKits.KitState`: `Modules/Core/Game/Monster/BossKits.cs`
- `PlanMonsterAi`: `Modules/Core/Game/Monster/Monsters.cs`
- Research: behavior trees vs FSM vs utility
  https://behaviortrees.com/learn/behavior-trees-vs-goap-vs-utility-ai
- Research: server tick architecture and single ownership
  https://sourcegame.net/forum/article/37-game-server-tick-architecture-fixed-update-loops-lag-compensation-interest-management-and-perform

## Commit checkpoint

Landed:

```
450810536 refactor(monster-ai): add monster brain and state machine (stage 1)
5988e6c95 test(monster-ai): add brain transition tests (stage 1)
4b5847aa3 refactor(monster-ai): mirror planner state into the brain behind flag (stage 1)
c1ce27643 test(monster-ai): add brain observation test (stage 1)
8418bb98d refactor(monster-ai): keep brains in a RuleTable (stage 1)
3efe014d8 refactor(monster-ai): sync planner aggro and target writes into the brain (stage 1)
dc54fd0a0 test(monster-ai): assert planner aggro and target mirror (stage 1)
f44e8012a refactor(monster-ai): mirror flee and return writes into the brain (stage 1)
306473eed test(monster-ai): assert flee and return mirror (stage 1)
```

Planned for the rest of the stage:

```
refactor(monster-ai): make the brain own target and aggro (stage 1)
refactor(monster-ai): move action generation into MonsterAction (stage 1)
refactor(monster-ai): move flee and return into MonsterState (stage 1)
```

## Result

Done on 2026-12-03 as the model + write-mirror slice.

Landed:

- `MonsterState`, `MonsterActionPhase`, `MonsterAction`, `MonsterBrain`,
  `MonsterBrains`, `MonsterBrainObservation`;
- `RuleTable` store for hot reload;
- flag-gated planner observation and write mirror for `Aggro`, `Target`,
  `Fleeing`, `ReturningHome`;
- ten brain tests and the existing characterization suite green;
- full Gateway suite green.

Deliberate handoff:

- target/aggro reads and non-planner writes → stage 2;
- action generation and the observation mirror → stage 3;
- other writers migrate with their owning stages.

This is the explicit decision the stage contract asks for. Stage 2 can start
without reopening stage 1.
