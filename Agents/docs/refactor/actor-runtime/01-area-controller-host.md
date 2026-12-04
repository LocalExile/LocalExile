# 01 - Area controller host and the Gruthkul migration

Status: planned. Parent: [PLAN.md](PLAN.md). Context: [00-context.md](00-context.md).

## Goal

Add one area-owned encounter host and move exactly one real controller - Gruthkul - onto it.

After this stage:

- Gruthkul is stepped once per area frame by the area, not once per player by `GameEvents.AreaTick`.
- The host has one async pass per area and never overlaps itself.
- Gruthkul's per-fight `Gate` is gone; the host's pass guard is the only serialization.
- Behavior, packets, phase timing and live output are unchanged.
- Every other boss stays on its current path.

## Non-goals

- No change to `BossEncounter`, `PhaseController` or `EncounterTimeline` (stage 2).
- No Atlas, static encounter or King migration.
- No new public API; the host is internal to the Game module.
- No data move to `world.db`.
- No cleanup of `IMonsterController` hooks yet.

## Current state

`GruthkulEncounter` (`Modules/Core/Game/Monster/GruthkulEncounter.cs`):

- `Tick(Player)` at `:56` checks area/connection state, finds the per-instance `Fight`, takes
  `fight.Gate`, and calls `Fight.Step` only when `IsMonsterRunner(player)` (`:66-72`).
- `Fight.Gate` is at `:111`; `Step` is at `:153`.
- `phaseModel` is a mirror at `:122`, not the authority; `LifePhaseGate` is still authoritative.
- Registration is `Act6To8Encounters.cs:108` (`AreaTick` + `InArea`), plus `PlayerLeaving` and
  `CleanupOnUnload` at `:109-110`.

The ordinary AI already has the pattern to copy (`MonsterAiSystem.cs`):

- one runtime per area (`RuleTable<GameArea, AreaAiRuntime>`, `:30`);
- one async pass, skipped while the previous one runs (`runtime.Pass`, `:100-115`);
- installed once per area from `StartMonsterAi` (`:66-80`);
- `AreaFrames.View` (`src/GameServer.Gateway/Connection/AreaFrames.cs:236-240`) is the area's
  first member still in it - the same runner ordinary monsters use.

Area systems are synchronous and must not wait (`AreaSystems.cs:8-11`); they may start an
area-owned task. Continuations of that task run in the area's frame context
(`AreaFrames.cs:55-70`), so the area still has one state owner.

## Design

### 1. Host type

New file: `Modules/Core/Game/Monster/AreaEncounterHost.cs`, inside the `Game` partial.

```
sealed class AreaEncounterRuntime
{
    public readonly EncounterPass Pass = new();
    public long Passes, Skipped;
}

sealed class EncounterPass
{
    Task current = Task.CompletedTask;
    public bool Busy => !current.IsCompleted;
    public bool TryStart(Func<Task> run) { ... }
}

static readonly RuleTable<GameArea, AreaEncounterRuntime> AreaEncounterRuntimes = new();
```

`EncounterPass.TryStart` is the ownership primitive:

- if `Busy`, return `false` and count a skip;
- otherwise store the started task, log a fault, and return `true`;
- a fault must never become an unobserved task exception.

`EncounterPass` is small and unit-testable without a live area.

### 2. Host registration

In `StartMonsterAi` (`MonsterAiSystem.cs:66`), after the `"monster ai"` system:

```
area.Systems.Add("encounter host", AreaPhase.Ai,
    a => AreaEncountersNext(a, frames), order: 1, source: source);
```

- `order: 1` runs after `"monster ai"` (`order: 0`) and the scheduler (`order: -1`).
  This makes scripted encounters deterministic relative to the ordinary pass; today their
  `AreaTick` order depends on the player-update loop.
- `source` is the module lifetime, so hot reload drops the host with the AI systems.

### 3. Pass entry

```
static void AreaEncountersNext(GameArea area, AreaFrames frames)
{
    if (!CurrentGameWork) return;
    var runtime = HostFor(area);
    if (frames.View is not { } runner || !EncounterRunnerCurrent(runner)) return;
    if (!runtime.Pass.TryStart(() => RunEncounters(runtime, area, runner))) runtime.Skipped++;
}

static async Task RunEncounters(AreaEncounterRuntime runtime, GameArea area, Player runner)
{
    // Stage 1: one entry. Later stages append without changing the guard.
    if (runner.Layout.Id == GruthkulEncounter.Area)
        await GruthkulEncounter.HostStep(runner);
}
```

`EncounterRunnerCurrent` is the same set the old `Tick` required:
`!Closed && !LeavingArea && Connection.PlayerSent` (and the area frame was not started for a
paused player). Do not add a life check; the old `Tick` had none.

`frames.View` is captured before the pass. If the runner leaves during the pass, the existing
`Step` guards and sends decide what happens; the next pass uses the new view. This is the same
behavior as the old per-player tick, but with one explicit owner.

### 4. Gruthkul entry

Split the current `Tick` into a guarded wrapper and an unguarded step:

```
public static Task Tick(Player player) => StepOnce(player);          // test/fallback only
internal static Task HostStep(Player player) => StepOnce(player);    // area host

static async Task StepOnce(Player player)
{
    if (player.Layout.Id != Area || !CurrentGameWork || !player.Connection.PlayerSent
        || player.Closed || player.LeavingArea || player.Paused) return;
    if (!Fights.TryGetValue(player.Instance, out var fight))
    {
        if (!player.Area.Monsters.Values.Any(m => m.Hostile && m.Variety?.Id == Boss)) return;
        fight = Fights.GetValue(player.Instance, _ => new Fight(player));
    }
    await fight.Step(player, AreaTime(player));
}
```

- Delete `Fight.Gate` and the `WaitAsync`/`Release` block.
- Keep `Tick` so the parity harness and a one-line rollback still work. Mark it
  `test/fallback only` in the comment.
- Remove the production `AreaTick` registration at `Act6To8Encounters.cs:108`, but keep
  `PlayerLeaving` and `CleanupOnUnload` there.
- Keep `Fights` keyed by `InstanceState` in this stage. Re-keying to `GameArea` is a separate
  decision after the host proves equivalent.

### 5. Trace

Extend the existing `Game_TRACE=ai` ownership line (`MonsterAiSystem.cs:47-61`) with:

```
host={runtime.Passes} hostSkipped={runtime.Skipped}
```

This is the live proof that the host runs and never overlaps.

## Work plan and commits

1. **`feat(actor-runtime): add the area encounter host`**
   - Add `AreaEncounterHost.cs` and `EncounterPass`.
   - Register the host in `StartMonsterAi`; no controller is migrated yet.
   - Add the trace counters.
   - Build and run the AI suite. Behavior must be identical; the host pass is empty.
2. **`refactor(gruthkul): step from the area host`**
   - Add `HostStep`, factor `StepOnce`, delete `Fight.Gate`.
   - Remove the Gruthkul `AreaTick` registration.
   - Keep `Tick`, `Leaving`, `CleanupOnUnload`.
3. **`test(actor-runtime): reject a second encounter pass`**
   - Unit-test `EncounterPass`: a pending pass rejects a second start, and a completed pass allows
     the next one.
4. **`docs(actor-runtime): record the Gruthkul host evidence`**
   - Fill the evidence section and update the status line only if the stage is delivered.

Do not combine 1 and 2: the host must be reviewable and revertible without touching Gruthkul.

## Parity contract

The following must stay identical:

- `StepOnce` early-return conditions and the per-instance fight lookup.
- `Fight.Step` call order: effects, hits, fissures, boss lookup, alive/cleanup, saved phases,
  target, init, phase check, shadow orbs, fissures, `CanAct`, wave, quake, upheaval, chase.
- `AreaTime(runner)` as the only clock.
- `EnsureBossBar` for every active player, including a late joiner.
- `Leaving` and `CleanupOnUnload` behavior.
- `MonsterSwing` / `MonsterAreaContact` calls and per-player packet order.
- No action may be sent twice because both the host and the old `AreaTick` still run.

Deliberate changes:

- At most one Gruthkul `Step` per area frame instead of one per player tick.
- Deterministic ordering after the ordinary AI pass.
- No `Gate`; a pass that is still running makes the next frame skip.

A skipped frame is safe because every action deadline is absolute (`now >= nextWaveAt`,
`nextQuakeAt`, ...). The next frame catches up; deadlines do not accumulate drift.

## Tests and evidence

Automated:

- `EncounterPassTests` (new, one test): second start rejected while the first is pending.
- Existing AI suite must stay green, especially `MonsterControllerTests`,
  `MonsterEncounterTimelineTests` and `AtlasBossDriveTests` (the latter proves no shared state
  broke).
- `CampaignActs6To10ParityTests` still covers the Gruthkul catalog entry (`:200`); it does not
  step the fight, so it is not sufficient alone.

Live, real client via `scripts/dev/live.ps1`:

- Enter `2_7_9` at an appropriate level, solo. Watch a full fight:
  - `[gateway] Gruthkul controller active`;
  - wave, quake and upheaval casts appear once per cadence;
  - sub-50% log and enrage buff;
  - fissure/orb damage and slow debuff;
  - boss bar on entry, death and cleanup.
- Two clients, second joins after the fight starts: boss bar appears, both take damage, no
  duplicate casts, no duplicate boss bar.
- Leave and re-enter the area: `Leaving` clears the slow, the saved phase is respected, no stale
  fight.
- Hot reload (`scripts/dev/live.ps1 -Only Gateway` or the module reload path): host is dropped and
  re-added, fight does not continue with a stale task, re-entry starts a clean fight.
- `Game_TRACE=ai`: `host=` increments, `hostSkipped` stays small (a long send may skip a frame),
  ownership invariant remains `ok`.

Record: area, class/level, solo/co-op, log excerpts, reload result, and the commit range.

## Research notes

- [Legacy Seam](https://martinfowler.com/bliki/LegacySeam.html) - the host is the seam/enabling
  point; the old `Tick` stays callable while the new path is observed.
- [Branch by Abstraction](https://martinfowler.com/bliki/BranchByAbstraction.html) - one
  abstraction, two implementations, then delete the old one.
- [Update Method](https://gameprogrammingpatterns.com/update-method.html) - one step per area
  frame; update order is part of the contract.
- [Keep async methods alive](https://learn.microsoft.com/en-us/dotnet/standard/asynchronous-programming-patterns/keep-async-methods-alive)
  - the host pass is stored and observed, not fire-and-forget.
- [Single Writer Principle](https://mechanical-sympathy.blogspot.com/2011/09/single-writer-principle.html)
  - one execution context owns the fight mutation; the `Gate` and per-player tick are not owners.

The annotated versions and limits are in [RESEARCH.md](RESEARCH.md#runtime-update-order-and-ownership).

## Rollback

- Revert the Gruthkul commit: restore the `AreaTick` line and `Fight.Gate`, delete `HostStep`.
- The host commit can stay (unused) or be reverted independently.
- No data or save migration is involved, so rollback is code-only.

## Risks and mitigations

| Risk | Mitigation |
|---|---|
| Host and old `AreaTick` both step during the transition | Remove the registration in the same commit that adds `HostStep`; assert one `controller active` log |
| `frames.View` changes mid-pass | Capture once; next pass uses the new view; same guards as today |
| A slow send skips frames | Deadlines are absolute; verify cadence live; `hostSkipped` in trace |
| Hot reload leaves an in-flight task | System source is the module lifetime; `CleanupOnUnload` stops the fight; test reload live |
| Removing `Gate` exposes a second caller | Only the host calls `HostStep`; `Tick` is test/fallback; grep before commit |
| Ordering change vs ordinary AI | Run after `"monster ai"`; compare live packet order and action cadence |
| `InstanceState` vs `GameArea` key | Keep `InstanceState` in this stage; re-key only with parity evidence |

## Exit checklist

- [ ] Host is registered once per area and appears in `AreaSystems`.
- [ ] Gruthkul has no production `AreaTick` subscription.
- [ ] `Fight.Gate` is gone; `hostSkipped` is observable.
- [ ] `EncounterPass` test passes.
- [ ] AI suite and Gateway suite pass.
- [ ] Solo and co-op live evidence recorded.
- [ ] Hot reload verified.
- [ ] Status line updated only if the stage is delivered.
- [ ] [PLAN.md](PLAN.md) stage status updated.

## References

- [PLAN.md](PLAN.md), [00-context.md](00-context.md)
- [02-shared-encounter-model.md](02-shared-encounter-model.md)
- `Modules/Core/Game/Monster/MonsterAiSystem.cs`
- `Modules/Core/Game/Monster/GruthkulEncounter.cs`
- `Modules/Core/Game/Monster/Act6To8Encounters.cs`
- `src/GameServer.Gateway/Connection/AreaFrames.cs`
- `src/GameServer.Gateway/Area/AreaSystems.cs`
- [dev/live-testing.md](../../dev/live-testing.md), [dev/performance.md](../../dev/performance.md)
