# 02 - Gruthkul on the shared encounter model

Status: planned. Depends on [01](01-area-controller-host.md). Parent: [PLAN.md](PLAN.md).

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

## Current state

After stage 1, `GruthkulEncounter.Fight` is the per-instance state:

- `phaseModel` (`GruthkulEncounter.cs:122`) is a local `PhaseController` mirror with two phases.
- `Step` (`:153`) reads `boss.LifePhases`, checks `CanAdvance`, and calls
  `LifePhaseGate.Begin`; only when the gate opens does it call `phaseModel.TryAdvance` and apply
  enrage (`:224-236`). This is the correct authority order and must be kept.
- The timeline types exist (`MonsterEncounterTimeline.cs`): `PhaseController` `:125`,
  `EncounterTimeline` `:164`, triggers/actions/events `:1-103`.
- `BossEncounter` (`BossEncounter.cs:6`) takes one `PhaseController` and one `EncounterTimeline` in
  its constructor. That is safe for a **per-instance** object and unsafe for a singleton registry
  controller, because `PhaseController` has a mutable index and `EncounterTimeline` has fired
  flags.
- `MonsterAiTimelines` (`MonsterAiDebug.cs:18`) registers `(timeline, startedAt, phases)` per
  monster; `Game.Snapshot` already reports the next events.

This is the key design constraint for the stage: **the model is per instance, the registry is
stateless.** Do not "solve" it by putting mutable phases in a registry row.

## Design

### 1. Definitions

Add immutable factories in `GruthkulEncounter`:

```
static class GruthkulPhases
{
    public static PhaseController New() => new(
    [
        new PhaseDefinition(0, "gruthkul", new(TriggerKind.LifePercent, 100)),
        new PhaseDefinition(1, "enraged", new(TriggerKind.LifePercent, 50)),
    ]);
}

static class GruthkulTimeline
{
    public static EncounterTimeline New() => new(
    [
        // Authored markers for debug and for later stages; one-shot.
        new TimelineEvent(0, null, TargetSelectorKind.Self,
            EncounterAction.SetState("gruthkul.started", 1)),
        new TimelineEvent(0, new Trigger(TriggerKind.Custom, 0, "enraged"),
            TargetSelectorKind.Self, EncounterAction.SetState("gruthkul.enraged", 1)),
    ]);
}
```

The exact event list is not a behavior contract. Keep it small and descriptive: start, enrage
marker, and any one-shot the fight already performs (the enrage roar is a candidate). Repeating
combat actions stay in `Step`.

If a later stage wants the timeline to execute actions, `Custom` maps to a fight method and the
event is the only trigger. That is not part of this stage.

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
- `BossEncounter.Bind` is called once when the boss is first found, and registers
  `Timeline`/`Phases` in `MonsterAiTimelines` for `Game.Snapshot`. If `Bind` cannot be called
  without a monster (it currently registers per monster), call it from the first `Step` after the
  boss lookup and guard it with a `bound` flag.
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
var context = new TriggerContext(elapsed, lifePercent, ...);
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
  (`GruthkulEncounter.cs:193-196`).
- Add an assertion/log when the model and gate disagree; it is the parity signal for the next
  stage.

### 4. Timeline

On each `Step`, after the boss is known:

```
double elapsed = now - StartedAt;
var due = Timeline.Due(elapsed, context);
foreach (var e in due) RecordEvent(e);   // trace/debug only in this stage
```

- `StartedAt` is the fight's first active step, not the bind time. Store it explicitly so
  `Game.Snapshot` and the debug trace agree.
- `TriggerContext.Custom` maps `"enraged"` to `enraged`; other keys return false.
- No event may send a packet, spawn an add or hit a player in this stage. That keeps parity
  trivial and makes the first "execute a timeline event" change a separate, testable commit in
  stage 4/5.
- `MonsterAiTimelines.Register` gets `Timeline`, `StartedAt`, and `Phases`. `Game.Snapshot` must
  show the same phase index and next events before and after a reload.

### 5. Debug surface

- `Game.Snapshot(player, bossId)` already reports phase, current effect, and next encounter
  events. Verify it shows the Gruthkul timeline after `Bind`.
- Do not add a chat command in Core; `/ai` stays a `gm-commands` mod concern.
- If a new trace line is useful, extend the existing `Game_TRACE=ai` output; do not add a second
  tracing system.

## Work plan and commits

1. **`refactor(gruthkul): extract phase and timeline definitions`**
   - Add `GruthkulPhases.New()` / `GruthkulTimeline.New()`.
   - No behavior change; the old `phaseModel` can still be constructed from the factory.
2. **`refactor(gruthkul): own the model per fight`**
   - Make `Fight` the per-instance adapter; replace `phaseModel` with `Phases`.
   - Register the timeline on the first boss step.
   - Keep the gate authoritative.
3. **`test(gruthkul): characterize the phase model`**
   - One test for the definitions and the timeline (see below).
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
  - `GruthkulPhases.New()` starts at index 0;
  - a `TriggerContext` at 51% cannot advance, at 50% can advance once, and a second advance at 0%
    stays at index 1;
  - `GruthkulTimeline.New().Next(0)` returns the authored events in order and `Due` marks one-shot
    events fired.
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

## Rollback

- Revert the model commit; the old local `phaseModel` and `Fight.Step` are self-contained.
- Definitions can stay if unused, or be reverted with the stage.
- No save or data migration.

## Risks and mitigations

| Risk | Mitigation |
|---|---|
| Model advances before the gate | Advance only inside the `Begin` success branch; log disagreements |
| Mutable phases shared across instances | Create per `Fight`; never store in `MonsterControllers` |
| Timeline start time drifts | Store `StartedAt` at the first active step, not at static construction |
| Debug view costs per step | `Due`/`Next` are bounded; call once per step; no per-player loop |
| Hot reload loses model state | Rebuild from the instance save; `Seek` to the saved phase index |
| Base class becomes a de facto singleton | Per-instance only in this stage; split definition/state before generic dispatch |

## Exit checklist

- [ ] Phase/timeline definitions are immutable and per-fight instances are independent.
- [ ] `LifePhaseGate` is still the transition authority.
- [ ] Timeline is registered and visible in `Game.Snapshot`.
- [ ] New model test passes; AI suite passes.
- [ ] Solo live transition and hot reload recorded.
- [ ] No mutable model state added to `MonsterControllers`.
- [ ] [PLAN.md](PLAN.md) stage status updated.

## References

- [PLAN.md](PLAN.md), [00-context.md](00-context.md), [01](01-area-controller-host.md)
- [03-atlas-boss-host.md](03-atlas-boss-host.md)
- `Modules/Core/Game/Monster/GruthkulEncounter.cs`
- `Modules/Core/Game/Monster/BossEncounter.cs`
- `Modules/Core/Game/Monster/MonsterEncounterTimeline.cs`
- `Modules/Core/Game/Monster/MonsterAiDebug.cs`
- [monster-ai.md](../monster-ai.md) - the debug/trace surface
