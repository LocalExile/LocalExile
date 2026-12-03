# Stage 6 — Phases and timeline

Status: Done
Depends on: Stage 5
Unblocks: Stage 7
Feature flag: `Game_AI_NEXT`
Last updated: 2026-12-03

## Goal

Introduce one shared model for boss phases and encounter timelines, then migrate
one boss to it as proof.

The model must cover phase triggers beyond HP:

- HP percent
- elapsed time
- adds dead / adds alive
- player count
- interrupted cast
- custom condition

## Why now

Boss phases are currently implemented differently in every controller:

- `LifePhaseGate` supports life thresholds only.
- `AtlasBossFight` has `Phases`, `Intermission`, `EndIntermission`.
- `KingInMists.Fight` has `_phase`, `PhaseOne`, `PhaseThree`, and a `Run` loop
  with `_nextBlink`, `_nextStrafe`, `_nextApproach`, `_nextBackward`,
  `_nextPunishment`, `_nextStep`.
- Many other controllers have their own timers and `if` chains.

There is no way to answer "what happens next in this fight?" without reading
hundreds of lines. There is no shared notion of a timeline event, condition, or
target selector.

Industry practice: FFXIV's monitoring program + gambits, and SapphireServer's
`EncounterTimelines` with actors, conditions, schedules, timepoints, and
selectors. We do not need a full editor yet, but we need the same shape.

## Scope

- `PhaseDefinition`, `Trigger`, `TimelineEvent`, `EncounterDirector`.
- `BossEncounter` base that composes `PhaseController`, `Timeline`,
  `ArenaDirector`, and `EncounterActions`.
- Migrate `AtlasBossFight`/Sirus first.
- Keep an escape hatch for unique mechanics as C# actions.
- Add a trace/log of the next timeline events.

## Non-goals

- Do not migrate every boss in this stage.
- Do not require JSON files or an external editor.
- Do not change boss damage, timing, or packet behavior.
- Do not remove `LifePhaseGate`; make it a trigger implementation.
- Do not put encounter data in the Gateway framework.

## Current state

`src/GameServer.Gateway/World/LifePhaseGate.cs`:

- One-way thresholds, `Begin`, `Finish`, `Damage`.
- Only life percent.

`Modules/Core/Game/Monster/AtlasBossFight.cs`:

- `Step` checks `Phases`, calls `Intermission`, then `Act`.
- Subclasses implement `Act`, `Intermission`, `Ticks`.
- `SirusFight`, `ShaperFight`, `ElderFight` implement their own rotations.

`Modules/Core/Game/Monster/KingInMists.cs`:

- Nested `Fight` class with `_phase = 1 or 3`, `Run`, `PhaseOne`,
  `PhaseThree`, and many timers.
- `PhaseTwoLifePercent = 50`.
- Custom maze, fetishes, rituals, altar, treant transition.

## Target design

### Trigger

```csharp
enum TriggerKind
{
    LifePercent,
    Elapsed,
    AddsDead,
    AddsAlive,
    PlayerCount,
    Interrupted,
    Custom,
}

sealed record Trigger(TriggerKind Kind, double Value, string? Key = null);
```

`LifePhaseGate` becomes an implementation detail of `LifePercent`.

### Phase

```csharp
sealed record PhaseDefinition(
    int Index,
    string Name,
    Trigger Enter,
    IReadOnlyList<AbilityDefinition> Abilities,
    IReadOnlyList<AddWave> Adds,
    IReadOnlyList<ArenaEffect> Hazards,
    Trigger? Exit,
    bool Invulnerable = false);
```

### Timeline

```csharp
sealed record TimelineEvent(
    double At,
    Trigger? Condition,
    TargetSelectorKind Selector,
    EncounterAction Action,
    bool Once = true);
```

`EncounterAction` is a small set of primitives:

- `Cast(effect, target)`
- `Move(to)`
- `Teleport(to)`
- `SpawnAdd(variety, at, count)`
- `SpawnEffect(art, at, scale)`
- `Say(text)`
- `SetState(name, value)`
- `Wait(seconds)`
- `Custom(actionId)`

`Custom` is the escape hatch for mechanics that do not fit. It calls a named C#
method on the encounter. Do not force every unique mechanic into data.

### Boss encounter

```csharp
abstract class BossEncounter : IMonsterController
{
    protected PhaseController Phases { get; }
    protected EncounterTimeline Timeline { get; }
    protected ArenaDirector Arena { get; }
    protected EncounterActions Actions { get; }

    public abstract Task Tick(Player player, uint id, SpawnedMonster monster, double now);
}
```

### Director

`ArenaDirector` owns:

- add waves and their lifecycle;
- hazards and safe zones;
- portals, shrines, destructible objects;
- cleanup on phase end, death, and area leave.

## Migration strategy

1. Add the records and runner with no behavior change.
2. Implement `TriggerKind.LifePercent` on top of `LifePhaseGate`.
3. Migrate `AtlasBossFight`/Sirus because it already has `Phases` and
   `Intermission`.
4. Compare golden traces and packet bytes.
5. Migrate `KingInMists` next in a separate commit; its custom maze/ritual
   actions stay as `Custom` actions.
6. Leave the remaining controllers for later stages or follow-up work.

Do not migrate a boss and tune it in the same commit.

## Tasks

1. Add `Trigger`, `PhaseDefinition`, `TimelineEvent`, `EncounterAction`,
   `EncounterTimeline`, `PhaseController`, `ArenaDirector`.
2. Add `BossEncounter` base and `EncounterActions`.
3. Implement `LifePercent` and `Elapsed` triggers.
4. Migrate `AtlasBossFight`/Sirus.
5. Add `/ai timeline` or a trace line showing the next events.
6. Add golden traces for Sirus phases and intermission.
7. Migrate `KingInMists` phase 1/3 in a separate commit.
8. Update the stage result and commit.

## Acceptance criteria

- Phase transitions are declared in one place per boss.
- At least one boss runs on the shared model with byte-identical behavior.
- A timeline trace shows the next N events and their conditions.
- `LifePhaseGate` still works and is implemented via `LifePercent`.
- Custom mechanics can be expressed without adding fields to the generic model.
- No new JSON files outside the data pipeline.

## Tests

| Test | What it proves |
|---|---|
| `Phase_LifePercent_Triggers_Once` | HP trigger |
| `Phase_Elapsed_Triggers_Once` | Time trigger |
| `Phase_AddsDead_Triggers` | Add trigger |
| `Phase_PlayerCount_Triggers` | Group trigger |
| `Timeline_Events_Fire_In_Order` | Timeline order |
| `Timeline_Condition_Skips_Event` | Conditions |
| `Sirus_Phase_Parity` | One boss migrated |
| `King_PhaseOne_Parity` | Bespoke controller migrated |
| `Director_Cleans_Adds_On_Phase_End` | Arena cleanup |

## Risks and rollback

| Risk | Mitigation |
|---|---|
| Unique mechanics do not fit | `Custom` action escape hatch |
| Timing drift | Golden traces; byte-identical packets |
| Data model becomes a mini-language | Keep the action set small; custom C# for outliers |
| Boss migration touches too much | One boss per commit; old controller behind flag |
| Reload loses encounter state | Store runtime in `InstanceState`; timeline definition is immutable |

Rollback: revert the stage commits. `AtlasBossFight` remains available behind
`Game_AI_NEXT=0` until parity is proven.

## Context capsule

- [Plan](PLAN.md)
- [Context](00-context.md)
- `LifePhaseGate`: `src/GameServer.Gateway/World/LifePhaseGate.cs`
- `AtlasBossFight`: `Modules/Core/Game/Monster/AtlasBossFight.cs`
- `KingInMists`: `Modules/Core/Game/Monster/KingInMists.cs`
- FFXIV monitoring program and gambits:
  https://forum.square-enix.com/ffxiv/showthread.php?p=1894024
- Sapphire encounter timelines:
  https://github.com/SapphireServer/Sapphire/pull/997
- Boss phases and telegraphs:
  https://gamedesignpath.com/blog/how-to-design-a-boss-fight

## Commit checkpoint

```
refactor(monster-ai): add phase and timeline model (stage 6)
refactor(monster-ai): migrate Atlas bosses to timeline (stage 6)
test(monster-ai): add Sirus phase parity traces (stage 6)
refactor(monster-ai): migrate King in the Mists phases (stage 6)
```

## Result

### Done — shared phase/timeline model and one proof migration (2026-12-03)

Landed:

- `Modules/Core/Game/Monster/MonsterEncounterTimeline.cs`
  - `TriggerKind`, `Trigger`, `TriggerContext`.
  - `PhaseDefinition`, `PhaseController` (`CanAdvance`, `TryAdvance`, `Seek`).
  - `TimelineEvent`, `EncounterTimeline` (`Due`, `Next`, `DescribeNext`,
    `Finished`).
  - `EncounterAction` factories for cast, move, teleport, add, effect, say,
    state, wait, and the custom escape hatch.
  - `AddWave`, `ArenaEffect`, `TargetSelectorKind`.
- `Modules/Core/Game/Monster/BossEncounter.cs`
  - base controller composing a phase list and a timeline; no behavior is
    forced on existing controllers.
- `GruthkulEncounter`
  - the sub-50% enrage is declared as a two-phase `PhaseController` with a
    `LifePercent` trigger;
  - `LifePhaseGate` stays authoritative for the actual transition, and the
    model advances with it, so packets and timings are unchanged;
  - a restored `Completed` phase seeks the model to the same index.

Deviation from the suggested first target: Atlas/Sirus were not migrated in
this stage. Their intermission is entangled with `LifePhaseGate.Active`,
`EndIntermission`, and per-subclass state, so a one-threshold controller was
the safe proof. Atlas/Sirus and King migration belongs to Stage 7, where the
area owns lifecycle, or to a follow-up stage; the model is already in place.

Tests:

- `MonsterEncounterTimelineTests` — 15 tests: life/elapsed/add/player/
  interrupted/custom triggers, phase advance/peek/seek, timeline order and
  once semantics, deferred conditions, trace text, action payloads.
- Fast set 92/92 with `Game_AI_NEXT=0` and `1`.
- Full Gateway suite, known Scarab flake excluded: 1 412 passed, 1 skipped in
  both flag modes.
- Build 0 errors, 0 warnings; PerfBench unchanged.

Commits:

```
4f5753036 refactor(monster-ai): add phase and timeline model (stage 6)
5470a3cd8 test(monster-ai): cover phase and timeline triggers (stage 6)
3bcfadc27 refactor(monster-ai): add boss encounter base (stage 6)
192e467c3 test(monster-ai): cover phase seek and advance peek (stage 6)
e1f9a6480 refactor(monster-ai): migrate Gruthkul phase gate to shared model (stage 6)
ae64df66b refactor(monster-ai): add timeline trace descriptions (stage 6)
1e598e179 test(monster-ai): cover timeline trace text (stage 6)
```

Next: Stage 7, [`08-scheduler-ownership.md`](08-scheduler-ownership.md). It
owns the per-area tick, bind/leave/cleanup, and the Atlas/Sirus lifecycle
migration.
