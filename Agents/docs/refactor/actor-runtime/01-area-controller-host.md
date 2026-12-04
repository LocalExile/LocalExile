# 01 - Area controller host and the Gruthkul migration

Status: delivered (2026-12-04). Parent: [PLAN.md](PLAN.md). Context: [00-context.md](00-context.md).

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

## Starting state (before the migration)

`GruthkulEncounter` (`Modules/Core/Game/Monster/GruthkulEncounter.cs`) as the refactor found it:

- `Tick(Player)` at `:56` checked area/connection state, found the per-instance `Fight`, took
  `fight.Gate`, and called `Fight.Step` only when `IsMonsterRunner(player)` (`:66-72`).
- `Fight.Gate` was at `:111`; `Step` is at `:153`.
- `phaseModel` is a mirror at `:122`, not the authority; `LifePhaseGate` is still authoritative.
- Registration was `Act6To8Encounters.cs:108` (`AreaTick` + `InArea`), plus `PlayerLeaving` and
  `CleanupOnUnload` at `:109-110`.

The ordinary AI already has the pattern to copy (`MonsterAiSystem.cs`):

- one runtime per area (`RuleTable<GameArea, AreaAiRuntime>`, `:24`);
- one async pass, skipped while the previous one runs (`runtime.Pass` field `:22`, busy check `:90`,
  assignment `:107`);
- installed once per area from `StartMonsterAi` (`:66-80`);
- `AreaFrames.View` (`src/GameServer.Gateway/Connection/AreaFrames.cs:238-250`) is the area's
  first member still in it - the same runner ordinary monsters use.

Area systems are synchronous and must not wait (`AreaSystems.cs:8-11`); they may start an
area-owned task. Continuations of that task run in the area's frame context
(`AreaFrames.cs:63-100`), so the area still has one state owner.

## Design

### 1. Host type

New file: `Modules/Core/Game/Monster/AreaEncounterHost.cs`, inside the `Game` partial.

```
sealed class AreaEncounterRuntime
{
    public readonly EncounterPass Pass = new();
}

sealed class EncounterPass
{
    Task current = Task.CompletedTask;
    public bool Busy => !current.IsCompleted;
    public Task Current => current;
    public long Passes { get; private set; }
    public long Skipped { get; private set; }
    public bool TryStart(Func<Task> run) { ... }
}

static readonly RuleTable<GameArea, AreaEncounterRuntime> AreaEncounterRuntimes = new();
```

`EncounterPass.TryStart` is the ownership primitive:

- if `Busy`, count a skip, return `false`;
- otherwise count a pass, store the started task, log a fault, and return `true`;
- a fault must never become an unobserved task exception.

The counters sit in the primitive, not the call site, so the unit test proves the guard without a
live area. `EncounterPass` is small and unit-testable.

### 2. Host registration

In `StartMonsterAi` (`MonsterAiSystem.cs:79`), after the `"monster ai"` system:

```csharp
area.Systems.Add("encounter host", AreaPhase.Ai,
    a => AreaEncountersNext(a, frames), order: 1, source: source);
```

- `order: 1` runs after `"monster ai"` (`order: 0`) and the scheduler (`order: -1`).
- `source` is the module lifetime, so hot reload drops the host with the AI systems.
- Both async passes still start within one frame and may interleave at their awaits: this is already
  the case today, where the boss tick is its own skippable async pass. Per-player sends keep their
  order inside a frame (`AreaDelta` is ordered by call order), and the boss is excluded from the
  ordinary planner (`MonsterPlanPhases.cs:282`), so no planned swing competes with `CastAction`.
- The trace counters are read from the same area runtime, so register only the system, not a second
  store.

### 3. Pass entry

```csharp
static void AreaEncountersNext(GameArea area, AreaFrames frames)
{
    if (!CurrentGameWork) return;
    if (frames.View is not { } runner || !HasEncounter(runner)) return;
    if (!AreaAiPlayerCurrent(runner, out var updates) || !IsMonsterRunner(runner)) return;
    var runtime = HostFor(area);
    runtime.Pass.TryStart(() => RunEncounters(runner, updates));
}
```

- `TryStart` counts the pass when it starts and the skip when the previous pass is still running;
  the counters are not duplicated at the call site.
- `HasEncounter` is the cheap area predicate. Fire-and-forget areas with no migrated encounter pay
  nothing; stage 1 makes it the Gruthkul area check.
- `AreaAiPlayerCurrent` is the ordinary pass's set (`MonsterAiSystem.cs:110-117`): `Instance is not
  null && !Closed && !LeavingArea && PendingTransfer is null && Connection.PlayerSent
  && PlayerUpdatesState is state && PlayerUpdatesCurrent(player, state)`. `View` already excludes
  closed, leaving and closed-output members, but not `PlayerSent`, not `PendingTransfer` and not a
  stale updates state, so the check stays.
- `IsMonsterRunner(runner)` is kept even when `frames.View` is known: it is the canonical check, and
  it is the code that rebuilds the instance's walks when the view changes (`SharedMonsters.cs:17-28`).
  On a frame where the ordinary AI pass is busy it returns before `MonsterAiPass.Run`
  (`MonsterAiSystem.cs:90`), so the host may be the only caller that frame.
- `frames.View` is captured before the pass. If the runner leaves during the pass, the existing
  `Step` guards and sends decide what happens; the next pass uses the new view.

The pass runs as the runner, exactly as the old tick did (`EveryAsPlayer` -> `AsPlayer`,
`PlayerTimers.cs:27`):

```csharp
static Task RunEncounters(Player runner, PlayerUpdatesState updates) =>
    AsPlayer(runner, updates, () => StepEncounters(runner));
```

`AsPlayer` sets `AreaUpdateContext`, `ProjectileOutputGuard` and `ActingPlayer`; without it
`SendWorldRecord`/`SendWorldBatch` lose the output guard and `AreaWait`/`AreaDelay` leave the area
frame. The values are needed for the duration of the pass. They do not flow back to the caller
after the awaited async method returns, so the host needs no restore of its own; the shared
`AsPlayer` is not changed in this stage.

### 4. Gruthkul entry

Split the current `Tick` into a guarded wrapper and an unguarded step:

```
public static Task Tick(Player player) => StepOnce(player, runnersOnly: true);   // test/fallback only
internal static Task HostStep(Player player) => StepOnce(player, runnersOnly: false); // area host

static async Task StepOnce(Player player, bool runnersOnly)
{
    if (player.Layout.Id != Area || !CurrentGameWork || !player.Connection.PlayerSent
        || player.Closed || player.LeavingArea || player.Paused) return;
    if (runnersOnly && !IsMonsterRunner(player)) return;
    if (!Fights.TryGetValue(player.Instance, out var fight))
    {
        if (!player.Area.Monsters.Values.Any(m => m.Hostile && m.Variety?.Id == Boss)) return;
        fight = Fights.GetValue(player.Instance, _ => new Fight(player));
    }
    await fight.Step(player, AreaTime(player));
}
```

- Delete `Fight.Gate` and the `WaitAsync`/`Release` block. The host is the only production caller;
  `Tick` has none (grep), and no test calls it.
- Keep `Tick` so a one-line rollback and any external parity harness still work. Mark it
  `test/fallback only` in the comment. If a mod is found calling it concurrently with the host, the
  minimal hardening is a `bool Stepping` skip on `Fight`, not a return to the semaphore.
- `Paused` stays in `StepOnce`: it was the old guard and `Step` checks it too. It cannot fire in
  co-op because a player may pause only when alone in the instance (`Connection.cs:47-52`), and a
  paused area skips `AreaSystems` entirely (`AreaFrames.cs:546-556`).
- Remove the production `AreaTick` registration at `Act6To8Encounters.cs:108`, but keep
  `PlayerLeaving` and `CleanupOnUnload` there.
- Keep `Fights` keyed by `InstanceState` in this stage. Re-keying to `GameArea` is a separate
  decision after the host proves equivalent.
- `Fight.Step` itself only acts for the runner but resolves effects and hazard damage against every
  `ActivePlayers(runner)` viewer; that stays unchanged, so a late joiner is still bound by
  `EnsureBossBar` on the next step.

### 5. Trace

Extend the existing `Game_TRACE=ai` ownership line (`MonsterAiSystem.cs:39-54`) with:

```
host={host.Pass.Passes} hostSkipped={host.Pass.Skipped}
```

Insert it after `paths=` and before `started=`, so `invariant=` stays the tail token. This is the
live proof that the host runs and never overlaps.

## Work plan and commits

1. **`feat(actor-runtime): add the area encounter host`**
   - Add `AreaEncounterHost.cs` with `AreaEncounterRuntime`, `EncounterPass`, the area table,
     `HostFor`, `AreaEncountersNext`, and a `RunEncounters` with **no controller dispatch yet**.
   - Register the host in `StartMonsterAi`; the pass runs through `AsPlayer` as the runner.
   - Add the trace counters.
   - Build and run the AI suite. Behavior must be identical; the host pass has no game body.
2. **`refactor(gruthkul): step from the area host`**
   - Add `HostStep`, factor `StepOnce`, delete `Fight.Gate`.
   - Add the single Gruthkul dispatch line to `RunEncounters`.
   - Remove the Gruthkul `AreaTick` registration.
   - Keep `Tick`, `Leaving`, `CleanupOnUnload`.
3. **`test(actor-runtime): reject a second encounter pass`**
   - One test: `EncounterPass` rejects a second start while the first is pending, and a completed
     pass allows the next one.
4. **`docs(actor-runtime): record the Gruthkul host evidence`**
   - Fill the evidence section and update the status line only if the stage is delivered.

Commit 1 must compile and change nothing observable without commit 2; keeping the dispatch out of
it makes both commits independently revertible in either order.

## Parity contract

The following must stay identical:

- `StepOnce` early-return conditions and the per-instance fight lookup.
- `Fight.Step` call order: effects, hits, fissures, boss lookup, alive/cleanup, saved phases,
  target, init, phase check, shadow orbs, fissures, `CanAct`, wave, quake, upheaval, chase.
- `AreaTime(runner)` as the only clock.
- `EnsureBossBar` for every active player, including a late joiner.
- `Leaving` and `CleanupOnUnload` behavior.
- `CastAction`/`SendMonsterAction` packets, `hits` timing, `ArenaHazards.Hit`/`Ground` damage and
  per-player packet order. Gruthkul does not call `MonsterSwing`/`MonsterAreaContact` directly.
- No action may be sent twice because both the host and the old `AreaTick` still run.

Deliberate changes:

- At most one Gruthkul `Step` per area frame instead of one per player tick.
- The step moves from the per-player update loop (the area's `Timers` phase,
  `Player.cs:1301`) to the area `Ai` phase, after the `"monster ai"` system starts. The ordinary pass
  is not awaited: both passes are async and may interleave at their awaits. This is the same shape
  the old per-player tick already had.
- No `Gate`; a pass that is still running makes the next frame skip.
- The pass runs as the runner through `AsPlayer`.

A skipped frame is safe because every action deadline is absolute (`now >= nextWaveAt`,
`nextQuakeAt`, ...). The next frame catches up; deadlines do not accumulate drift.

## Tests and evidence

Automated:

- `AreaEncounterHostTests` (new, one test): a pending `EncounterPass` rejects a second start, and a
  completed pass allows the next one. The test drives `EncounterPass` through
  `AreaEncounterRuntime` with a `TaskCompletionSource`-gated first run; no live `AreaFrames` driver.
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

## Evidence

Stage 1, 2026-12-04. Local branch `refactor/actor-runtime-stage-1`, base `18ec3c584`.

Commits:

- `410960d81` feat(actor-runtime): add the area encounter host
- `1c4c8ae05` refactor(gruthkul): step from the area host
- `55d1e6efd` test(actor-runtime): reject a second encounter pass

Automated:

- `dotnet build GameServer.slnx`: 0 warnings, 0 errors.
- AI fast set: 132/132 before the host, 132/132 after commit 1, 133/133 after the migration and the
  new test.
- Gateway stage gate (`FullyQualifiedName!~ScarabEncounterTests.Scarab_encounters_use_generated_shrines`):
  1463 passed, 1 skipped (`PublishedGmCommandsTests.Published_mod_sends_position_and_death_screen`),
  0 failed.
- Data and Core suites: 47/47 and 568/568, matching the baseline.

Live, solo, 2026-12-04, real client through `scripts/dev/live.ps1` (local dev account, level 1
character, `/god immune` so the observation outlives Gruthkul's hits):

- Area `2_7_9`, instance 2, boss `0x8000002` at (143, 902), player teleported to (150, 900).
- `[gateway] Gruthkul controller active for 0x8000002 (enraged=False)` appeared once for the
  instance, followed by the `02BC ... boss_life_bar 1, aggro 1` state machine packet.
- Casts stayed on cadence with no duplicates: `[Gruthkul] Despair Wave 1`, `Earthquake`,
  `Upheaval`, then Wave 2, Earthquake, Upheaval, Wave 3, ... each once per deadline.
- `Game_TRACE=ai` on the same area: `host=573` at frame 600, `host=1173` at frame 1200,
  `host=1773` at frame 1800, `hostSkipped=0`, `invariant=ok` in all three samples.
- Hot reload: the Game module was rebuilt while the Gateway ran (`[modules] Game: 45079 methods
  compiled in 242 ms`), the host state reset to `host=5` / `scheduler=0 planned=0`, a new
  `Gruthkul controller active` appeared after re-entry, casts resumed with no stale actions, and
  the next sample was `host=574`, `invariant=ok`.

Co-op is not run yet: the bridge exposes `/invite` but no party-accept/UI action, and a second
account must join the first player's instance through the real client. That is the remaining gate.

Co-op, 2026-12-04, two real clients (one session client, one normal client), same party and instance:

- A (GruthkulTest) was already in `2_7_9` instance 2; B (GruthkulBuddy) joined the party and the log
  shows `transfer: joins party instance 2` and B's ticket `instance 2, area 2_7_9`.
- One `Gruthkul controller active` for the instance. Every cast was one action: the same packet hex
  was sent once to each connection (`Despair Wave 3`, `Earthquake`, `Upheaval`), not a second
  `CastAction` per player. That is the single-step proof.
- A late joiner does not get a second `ShowBossLifeBar` call, but the bar record is added to
  `AreaDelta` and broadcast to every viewer (`Program.WorldOutput.cs:118-131`), and
  `BossLifeBarRecord` replays it on join. The per-area `AreaShown.BossBars` set is the broadcast
  design, not a missing-bar bug. This applies to every `EnsureBossBar` user and is carried into the
  multi-viewer bind work of stages 3-4.

During the co-op run the user reported the boss "running in place". The authored movement is
`Walk.Order`/`MoveToward`/`StepChaseOrMelee`, untouched by this stage; `CastAction` orders a
zero-length walk at the boss's own cell for the cast (`GruthkulEncounter.cs:259-262`), which a client
can render as a run-in-place during a cast. No walk or pathfinding code changed in this branch; the
observation stays open until it is reproduced on base `18ec3c584` and on the branch with the same
area/seed and network mode.

Tooling note: the local `offline`/`offline2` accounts were created in `data/auth.db` (untracked dev
data); the bridge needed frida 17.9.1 with `frida.RPCException` read from `frida.core`, so
`scripts/dev/client_control.py` was patched for the runs and reverted afterwards. No tooling change
is part of this stage.

Known pre-existing, not introduced here: `CastAction` -> `SendAfter` (`Resync.cs:322`) starts the
delayed channel-finished send with `_ = AreaFrames.Start`. It only sends a packet, does not mutate
the fight, and is shared by all scripted bosses; this stage leaves it unchanged.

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

Applied in this stage:

- Legacy Seam / Branch by Abstraction -> one host seam, `Tick` kept callable, only Gruthkul moved,
  old registration deleted in the migration commit.
- Update Method -> one pass per area frame, `order: 1`; the pass is not awaited and interleaves at
  its awaits exactly as the old per-player tick did.
- Keep async methods alive / TAP -> `EncounterPass` stores the task, observes a fault and returns
  `false` for a busy pass; no `_ =` is introduced.
- Single Writer Principle -> the host is the only production caller of `HostStep`; the `Gate` is
  removed instead of being kept "just in case".

## Rollback

- Revert the Gruthkul commit first: it restores the `AreaTick` line and `Fight.Gate`, removes
  `HostStep` and the dispatch line.
- The host commit can then be reverted independently; its `RunEncounters` has no dispatch, so it
  changes nothing observable.
- Reverting only the host commit while the migration stands removes the only owner - do not do it.
- No data or save migration is involved, so rollback is code-only.

## Risks and mitigations

| Risk | Mitigation |
|---|---|
| Host and old `AreaTick` both step during the transition | Remove the registration in the same commit that adds `HostStep`; assert one `controller active` log |
| `frames.View` changes mid-pass | Capture once; next pass uses the new view; same guards as today |
| A slow send skips frames | Deadlines are absolute; verify cadence live; `hostSkipped` in trace |
| Hot reload leaves an in-flight task | System source is the module lifetime; `CleanupOnUnload` stops the fight; the pass re-checks `CurrentGameWork`; test reload live |
| Removing `Gate` exposes a second caller | Only the host calls `HostStep`; `Tick` is test/fallback; grep before commit |
| `View` is not a full runner check | Mirror `AreaAiPlayerCurrent` and keep `IsMonsterRunner` |
| `InstanceState` vs `GameArea` key | Keep `InstanceState` in this stage; re-key only with parity evidence |

## Exit checklist

- [x] Host is registered once per area and appears in `AreaSystems`.
- [x] The pass runs as the runner (`AsPlayer`).
- [x] Gruthkul has no production `AreaTick` subscription.
- [x] `Fight.Gate` is gone; `hostSkipped` is observable.
- [x] `AreaEncounterHostTests` passes.
- [x] AI suite and Gateway suite pass.
- [x] Solo and co-op live evidence recorded.
- [x] Hot reload verified.
- [x] Status line updated.
- [x] [PLAN.md](PLAN.md) stage status updated.

## References

- [PLAN.md](PLAN.md), [00-context.md](00-context.md)
- [02-shared-encounter-model.md](02-shared-encounter-model.md)
- `Modules/Core/Game/Monster/MonsterAiSystem.cs`
- `Modules/Core/Game/Monster/GruthkulEncounter.cs`
- `Modules/Core/Game/Monster/Act6To8Encounters.cs`
- `src/GameServer.Gateway/Connection/AreaFrames.cs`
- `src/GameServer.Gateway/Area/AreaSystems.cs`
- [dev/live-testing.md](../../dev/live-testing.md), [dev/performance.md](../../dev/performance.md)
