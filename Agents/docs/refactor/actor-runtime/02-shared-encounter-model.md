# 02 - Gruthkul on the shared encounter model

Status: delivered (2026-12-04). Depends on [01](01-area-controller-host.md). Parent: [PLAN.md](PLAN.md).

## Goal

Make the shared phase/timeline model real on one encounter:

- `PhaseController` and `EncounterTimeline` are created **per fight instance**, not per static
  controller.
- Gruthkul's phase order and authored schedule live in immutable definitions, not in ad-hoc
  fields.
- `BossEncounter` is the adapter that exposes the model; the fight registers its timeline for
  debug.
- `LifePhaseGate` remains the authority for the actual phase transition until parity is proven.
- The rotation, damage, packets and enrage behavior do not change.

## Non-goals

- Do not replace `LifePhaseGate` with `PhaseController` in this stage.
- Do not move the repeating wave/quake/upheaval cadence into the timeline; it is dynamic
  (enrage intervals and distance gates) and needs a repeat model that `EncounterTimeline` does
  not have.
- Do not put the per-instance model in the static `MonsterControllers` registry.
- Do not migrate another boss.
- Do not move data to `world.db`.

## Starting state

After stage 1, `GruthkulEncounter.Fight` is the per-instance state:

- `phaseModel` (`GruthkulEncounter.cs:124-128`) is a local `PhaseController` mirror with two phases.
- `Step` (`:155`) reads `boss.LifePhases`, checks `CanAdvance`, and calls `LifePhaseGate.Begin`;
  only when the gate opens does it call `phaseModel.TryAdvance` and apply enrage (`:216-229`). This
  is the correct authority order and must be kept.
- The timeline types exist (`MonsterEncounterTimeline.cs`): `PhaseController` `:125`,
  `EncounterTimeline` `:164`, triggers/actions/events `:1-104`.
- `BossEncounter` (`BossEncounter.cs:6`, `internal`) takes one `PhaseController` and one
  `EncounterTimeline` in its constructor and is an `IMonsterController`. `Bind` registers the
  timeline per monster (`MonsterAiTimelines.Register(monster, Timeline, AreaTime(player), Phases)`);
  calling it twice replaces the entry and resets `StartedAt`. Nothing subclasses it in production.
- `MonsterAiTimelines` (`MonsterAiDebug.cs:18`) registers `(timeline, startedAt, phases)` per
  monster; `Game.Snapshot` already reports the next events.
- There is no `StartedAt` field on the fight. The first active step is the `initialized` block
  (`GruthkulEncounter.cs:193-209`).
- There is no Gruthkul-specific `MonsterControllers` row. The shared `act-6-to-8` predicate
  (`MonsterControllers.cs:100`) matches Gruthkul's variety and is stateless; the fight must not be
  added to that registry because it would be a per-process singleton with mutable phases.

This is the key design constraint for the stage: **the model is per instance, the registry is
stateless.** Do not "solve" it by putting mutable phases in a registry row.

## Design

### 1. Definitions

Add immutable factories in `GruthkulEncounter` (nested `internal`, so a public member never returns
an internal type):

```
internal static class GruthkulPhases
{
    public static PhaseController New() => new(
    [
        new PhaseDefinition(0, "gruthkul", new(TriggerKind.LifePercent, 100)),
        new PhaseDefinition(1, "enraged", new(TriggerKind.LifePercent, 50)),
    ]);
}

internal static class GruthkulTimeline
{
    public static EncounterTimeline New() => new(
    [
        new TimelineEvent(0, null, TargetSelectorKind.Self,
            EncounterAction.SetState("gruthkul.started", 1)),
    ]);
}
```

The timeline is a single descriptive start marker. It does not execute: no `Due`, no `Custom`
mapping, no packet and no state write in this stage. The repeating wave/quake/upheaval cadence stays
in `Step`.

### 2. Per-instance adapter

`Fight` becomes the per-instance `BossEncounter` (or holds one):

```
sealed class Fight : BossEncounter
{
    public Fight(Player owner) : base(GruthkulPhases.New(), GruthkulTimeline.New()) { ... }

    public override string Name => "gruthkul";
    public override bool Matches(MonsterCatalog.Variety v) => v.Id == Boss;

    public override async Task Tick(Player player, uint id, SpawnedMonster monster, double now)
        => await Step(player, now);

    public async Task Step(Player runner, double now) { ... }   // existing body
}
```

- Create the fight lazily as today (`Fights.GetValue(player.Instance, _ => new Fight(player))`).
- Do **not** add this fight to `MonsterControllers`; the registry row remains the Act 6-8
  predicate until the host dispatches controllers in a later stage.
- Call `Bind` once, as the first statement after `initialized = true` in the first active step. The
  base registers `Timeline`/`Phases` in `MonsterAiTimelines` for `Game.Snapshot`, and its
  `Game.AreaTime(player)` equals the step's `now` there. `initialized` is the once-guard; do not add
  a second `bound` flag, and do not override `Bind` (it has no `now` to choose a start).
- Set `startedAt = AreaTime(runner)` immediately before `Bind` in the same synchronous block.
  `MonsterAiTimelines` keeps the debug start; the fight keeps `startedAt` only because
  `TriggerContext.Elapsed` needs it. `Bind` reads the same area clock and does not yield today, so
  the two starts cannot drift a frame apart.
- `HostStep` from stage 1 can call `fight.Tick`/`fight.Step`; keep one entry so the host does not
  need to know about the interface yet.

A note on the base class: `BossEncounter` currently mixes "controller" (`IMonsterController`) and
"model holder" (phases + timeline). That is acceptable for a per-instance `Fight`. Before the
registry dispatches controllers generically (stage 3/5), split the base into a definition/state
pair or make the controller factory per instance. Do not leave a mutable `PhaseController` in a
singleton.

### 3. Phase authority

Keep the existing order, only replace the field:

```
var phases = boss.LifePhases!;
var context = new TriggerContext(now - startedAt, lifePercent);
if (!enraged && phases.Completed < 1 && Phases.CanAdvance(context)
    && phases.Begin(boss.Life, boss.MaxLife))
{
    Phases.TryAdvance(context, out _);
    ApplyEnrage(runner, boss);
    MarkPhaseCompleted(runner.Instance, PhaseKey, 0);
    phases.Finish();
    await SpawnTimedEffect(...);   // roar, unchanged
}
```

- `CanAdvance` is an observation; `LifePhaseGate.Begin` is still the transition.
- If the gate fails (for example, the boss is already past the threshold through a save), the
  model must not advance. Call `Phases.Seek(1)` on the same saved-phase path that seeks today
  (`GruthkulEncounter.cs:200-204`).
- `TriggerContext.Elapsed` must be `now - startedAt`, not `now`: area time starts at server boot,
  so an `Elapsed` trigger would be instantly true. `LifePercent` ignores it, so the enrage behavior
  is unchanged. There is no separate assertion/log: `CanAdvance` is a precondition of `Begin`, so a
  disagreement branch cannot fire. The live parity signal is `Game.Snapshot`'s phase index against
  the saved phase.

### 4. Timeline

Do **not** call `Timeline.Due` in `Step`. `Due` allocates a list and marks one-shot events fired;
`Next` filters those same flags, so firing the marker with nothing to execute would only blank the
debug view. The timeline exists as the registered description of the fight:

- `Bind` registers `Timeline`, the step's `now`, and `Phases` with `MonsterAiTimelines`.
- `Game.Snapshot` reports `PhaseOf` (the per-fight phase index). The single `At=0` marker is not in
  `NextEvents` after the first step (`Next` keeps events with `At >= elapsed`); that is intended
  until a later stage executes events.
- No event may send a packet, spawn an add or hit a player in this stage. That keeps parity
  trivial and makes the first "execute a timeline event" change a separate, testable commit in
  stage 4/5.
- The `At=0` marker is a `SetState("gruthkul.started", 1)` description; it is never executed and has
  no store to write to.

### 5. Debug surface

- `Game.Snapshot(player, bossId)` already reports phase, current effect and next events. Verify the
  Gruthkul phase index after `Bind`; the start marker is not expected in `NextEvents` after the
  first step.
- Do not add a chat command in Core; `/ai` stays a `gm-commands` mod concern.
- If a new trace line is useful, extend the existing `Game_TRACE=ai` output; do not add a second
  tracing system.

## Work plan and commits

1. **`refactor(gruthkul): extract phase definitions`**
   - Add `GruthkulPhases.New()`; `phaseModel = GruthkulPhases.New()`.
   - No behavior change.
2. **`refactor(gruthkul): own the model per fight`**
   - Make `Fight` the per-instance `BossEncounter`; replace `phaseModel` with `Phases`.
   - Add `GruthkulTimeline.New()`, `startedAt`, `Bind` and the `now - startedAt` context.
   - Keep the gate authoritative; no `Due`.
3. **`test(gruthkul): characterize the phase model`**
   - One test for per-fight independence, the 50% threshold and the authored timeline.
4. **`docs(actor-runtime): record the Gruthkul model evidence`**
   - Fill evidence; update the stage status.

## Parity contract

- `LifePhaseGate.Begin` remains the only transition; the model advances only when it opens.
- Saved phases (`SyncSavedPhases`, `MarkPhaseCompleted`, `Seek`) behave exactly as today.
- Enrage stats, buff row 868, roar timing and all action cadences are unchanged.
- Timeline events do not send packets or change state in this stage.
- `Game.Snapshot` additions are read-only and allocation-bounded; they must not enter the hot
  path more than once per fight step.
- No new mutable state in `MonsterControllers`.

## Tests and evidence

Automated:

- New `GruthkulEncounterModelTests` (one test):
  - two `GruthkulPhases.New()` calls are independent: advancing one leaves the other at 0;
  - a `TriggerContext` at 51% cannot advance, at 50% can advance once, and a second advance at 0%
    stays at index 1;
  - `GruthkulTimeline.New().Events` has the one authored start marker.
- `MonsterEncounterTimelineTests` stays green.
- `MonsterAiDebugTests` stays green; extend it only if the snapshot contract changes.
- AI suite and Gateway suite.

Live:

- Gruthkul solo: boss enters enrage exactly once at 50%, roar once, no duplicate buff, no
  duplicate wave.
- Death and re-entry: saved phase honored, model not ahead of the gate.
- `Game_TRACE=ai` / `Game.Snapshot`: phase index and next timeline events are visible and match
  the live transition.
- Hot reload mid-fight: model state is rebuilt from the instance save and does not double-advance.

## Evidence

Stage 2, 2026-12-04. Local branch `refactor/actor-runtime-stage-1`, base `f8d3c666c`.

Commits:

- `e3fc6e498` refactor(gruthkul): extract phase definitions
- `1cc4e193f` refactor(gruthkul): own the model per fight
- `8d1f47d76` test(gruthkul): characterize the phase model

Automated:

- Focused set (model, timeline, debug, controllers, host, campaign parity, Atlas): 35/35.
- Gateway stage gate: 1464 passed, 1 skipped
  (`PublishedGmCommandsTests.Published_mod_sends_position_and_death_screen`), 0 failed.

Live, `2_7_9`, level-1 dev character, `/god immune` and `/set_stat physical_damage_+%`:

- Enrage crossed exactly at 50%: one run went `337554 -> 168777` life and logged
  `Gruthkul 0x8000002: sub-50% HP enraged!` once; further hits did not log it again.
- Re-entering the same live instance reuses the same `Fight` (no second `controller active`), so
  that path does not exercise the saved phase.
- Hot reload mid-fight is the saved-phase proof: the module was rebuilt, `RuleTables` emptied the
  fights, a new `Fight` initialized from the instance save, and the log shows
  `Gruthkul controller active ... (enraged=True)` with **no second `sub-50%`**. `Phases.Seek(1)`
  restored the model and `ApplyEnrage` re-applied the state without re-firing the transition.
- `Game.Snapshot`'s phase index is not exposed through `gm-commands`; the debug model stays covered
  by `MonsterAiDebugTests`, and the restored `enraged` state above is the live parity signal.

## Research notes

- [State](https://gameprogrammingpatterns.com/state.html) - authored FSMs/HFSMs fit small phase
  sets; the article also explains where an FSM stops being enough.
- [Structural Architecture: Tricks of the Trade](https://gameaipro.com/papers/structural-architecture-tricks-of-the-trade.html)
  - keep hierarchy/modularity, do not force one AI architecture; phase-only state belongs to the
  phase.
- [A Programming Model for Boss Encounters in 2D Action Games](https://doi.org/10.1609/aiide.v12i2.12891)
  - authored boss behavior + separate world state/encounter direction.
- [Characterization Testing](https://michaelfeathers.silvrback.com/characterization-testing) - record
  the old phase transition before the model becomes authoritative.

The annotated versions and limits are in [RESEARCH.md](RESEARCH.md#authored-boss-behavior-and-encounter-direction).

Applied in this stage:

- State -> the two-phase authored FSM stays; the controller is created per fight, not once per
  process.
- Game AI Pro / Siu et al. -> behavior, world state and encounter direction stay separate; the
  timeline describes but does not execute.
- Characterization Testing -> the model test records per-fight independence and the 50% threshold.
- Single Writer Principle -> the fight owns its `PhaseController`/`EncounterTimeline`; the registry
  stays stateless.

## Rollback

- Revert the adapter commit (`1cc4e193f`); `e3fc6e498` still compiles and is used by the remaining
  `phaseModel`.
- The test commit is independent and can stay or be reverted with the stage.
- No save or data migration.

## Risks and mitigations

| Risk | Mitigation |
|---|---|
| Model advances before the gate | Advance only inside the `Begin` success branch; `CanAdvance` is a precondition, not the transition |
| Mutable phases shared across instances | Create per `Fight`; never store in `MonsterControllers` |
| Timeline start drifts | `startedAt` and `Bind` read the same area clock in one synchronous block; the debug start stays in `MonsterAiTimelines` |
| Debug view costs per step | No `Due` in `Step`; `Game.Snapshot` reads the registered timeline on demand |
| Hot reload loses model state | Rebuild from the instance save; `Seek` to the saved phase index |
| Base class becomes a de facto singleton | Per-instance only in this stage; split definition/state before generic dispatch |

## Exit checklist

- [x] Phase/timeline definitions are immutable and per-fight instances are independent.
- [x] `LifePhaseGate` is still the transition authority.
- [x] Timeline is registered and visible in `Game.Snapshot`.
- [x] New model test passes; AI suite passes.
- [x] Solo live transition and hot reload recorded.
- [x] No mutable model state added to `MonsterControllers`.
- [x] [PLAN.md](PLAN.md) stage status updated.

## References

- [PLAN.md](PLAN.md), [00-context.md](00-context.md), [01](01-area-controller-host.md)
- [03-atlas-boss-host.md](03-atlas-boss-host.md)
- `Modules/Core/Game/Monster/GruthkulEncounter.cs`
- `Modules/Core/Game/Monster/BossEncounter.cs`
- `Modules/Core/Game/Monster/MonsterEncounterTimeline.cs`
- `Modules/Core/Game/Monster/MonsterAiDebug.cs`
- [monster-ai.md](../monster-ai.md) - the debug/trace surface
