# 03 - Atlas boss host (one base, fifteen subclasses)

Status: planned. Depends on [01](01-area-controller-host.md). Parent: [PLAN.md](PLAN.md).

## Goal

Move the whole `AtlasBossFight` family onto the area host without touching the authored subclasses.

After this stage:

- `AtlasBosses.Tick` runs once per area pass, not once per player `AreaTick`.
- Every player in the area is bound to a fight before the single step runs, so a late joiner
  still gets the bar and the effects.
- Each fight is stepped once by the area's runner.
- The per-fight `Gate` is gone; the host pass is the only serialization.
- `SwingWith` no longer fire-and-forgets; the area `IntentExecutor` owns the action task.
- All 15 `AtlasBossFight` subclasses keep their `Act`/`Intermission` code unchanged.

## Non-goals

- No rewrite of any `AtlasBossFight` subclass.
- No change to `LifePhaseGate`, intermission thresholds or shields.
- No `BossEncounter` conversion of the Atlas family in this stage.
- No Sirus model unification; the static `Sirus.Fight` fallback stays where it is.
- No data move to `world.db`.

## Current state

- `GameModule.cs:320` registers `GameEvents.Always((player, _) => AtlasBosses.Tick(player))`.
- `AtlasBosses.Tick` (`AtlasBosses.cs:659`):
  - returns early for a connection that is not sent/closed/leaving;
  - scans `player.Area.Monsters` for Atlas varieties (`MonsterControllers.For(...) is AtlasBossController`)
    and for the remaining Sirus fallback actors;
  - calls `controller.Tick` -> `TickFight`, or `TickFight` directly;
  - `TickFight` creates the fight, calls `Bind(player)` and steps only for `IsMonsterRunner(player)`,
    under `fight.Gate`.
- `AtlasBossFight` (`AtlasBossFight.cs`): `Gate` `:20`, `players` `:23`, `Bind` `:62`, `Step` `:76`,
  `SwingWith` `:129`, `_ = Run(...)` `:137`; `Watchers` `:280`, `All` `:285`.
- State is a per-instance `Store` (`AtlasBosses.cs:722`).
- Because the tick is per player, a two-player instance calls `AtlasBosses.Tick` twice per frame.
  `Bind` is idempotent per player and `IsMonsterRunner` limits stepping, but the ownership is still
  connection-centric.

## Design

### 1. Host entry

Append the Atlas entry to the stage 1 pass (`AreaEncounterHost.cs`):

```
static async Task RunEncounters(AreaEncounterRuntime runtime, GameArea area, Player runner)
{
    if (runner.Layout.Id == GruthkulEncounter.Area)
        await GruthkulEncounter.HostStep(runner);
    await AtlasBosses.Tick(runner);          // scans; cheap no-op in areas without a fight
}
```

Remove `GameModule.cs:320` (`AreaTick.Always(AtlasBosses.Tick)`). Keep the cleanup, stat-source and
`PlayerLeaving` registrations at `:396-398`.

`AtlasBosses.Tick` stays as the single area entry; its early-return checks remain as a guard. It may
be called only from the host after this commit.

### 2. Bind every viewer, step once

Change `AtlasBosses.Tick` and `TickFight` so the per-fight work is:

```
var viewers = ActivePlayers(runner);          // area's players, join order
foreach (var (id, monster, _) in found)
    await TickFight(runner, id, monster, now, viewers);

internal static async Task TickFight(Player runner, uint id, SpawnedMonster monster, double now,
    Player[]? viewers = null)
{
    var fight = GetOrCreate(id, monster, runner);
    foreach (var viewer in viewers ?? ActivePlayers(runner))
        await fight.Bind(viewer);              // idempotent; shows the bar once
    if (!IsMonsterRunner(runner)) return;      // the host passes the view; this is a safety net
    await fight.Step(runner, now);
}
```

- Bind before step. A player who joins between frames is in `ActivePlayers` on the next pass and is
  bound before the next step, so `All`/`Watchers` include them.
- `viewers` is computed once per host pass, not once per fight, to avoid an array per fight.
- The Sirus fallback branch keeps the same `TickFight` call and therefore gets the same binding.
- `AtlasBossController.Tick` can delegate to `TickFight` or become unused; either way it must not
  bind or step twice. Prefer direct `TickFight` in the scan and keep the controller for
  `Matches`/`SkillsFor`.

### 3. Remove the per-fight gate

- Delete `AtlasBossFight.Gate` and the `WaitAsync`/`Release` in `TickFight`.
- The host pass never overlaps itself, so one `Step` per fight is guaranteed.
- `TickFight` may still be called directly by tests; document that it is single-owner and must not
  be used by a second production path.
- If a temporary fallback is needed, keep `AtlasBosses.Tick` callable but remove its `AreaTick`
  subscription; do not keep both paths live.

### 4. Executor-owned swings

Replace the fire-and-forget in `SwingWith`:

```
action = ++boss.ActionGeneration;
busyUntil = Math.Max(busyUntil, now) + attack.Seconds + 0.2;
bool started = Game.ExecutorFor(player.Area).Start(boss, action, () => Run(player, action, attack, area, radius, effect));
if (!started)
    Console.WriteLine($"[gateway] {Name} 0x{id:x} skill {effect} rejected: another action owns the body");
```

- `IntentExecutor.Start` already tracks one active/pending action per body and releases the
  generation when the task ends; a rejected start means the body is still busy (a bug in
  `busyUntil`), so log it rather than starting a second task.
- `Run` keeps its exception handling and never throws to the caller.
- This also makes `Game_TRACE=ai` ownership counts include scripted boss swings.
- Do not move `Effect`, `Move`, `Teleport` or `Hit` to the executor in this stage; they are awaited
  by `Step` and already ordered.

### 5. Sirus note

`AtlasBosses.Tick` keeps the old scan fallback for Sirus actors:

```
else if (IsBoss(monster.Variety)
    && !(player.Layout.Id == Sirus.Area && monster.Variety?.Id is Sirus.Body or Sirus.Throne))
    found.Add(...);
```

Do not change which Sirus model is authoritative in this stage. Record the observed behavior
(static `Sirus.Fight` vs `SirusFight`) in the evidence section; stage 5 can clean it up.

## Work plan and commits

1. **`refactor(atlas): bind all viewers and step once per area`**
   - Add the host entry and remove the `AreaTick` registration.
   - Compute viewers once; bind every viewer in `TickFight`; keep `Gate` for this commit.
   - Run `AtlasBossDriveTests`; this commit should be behavior-identical for solo.
2. **`refactor(atlas): remove the per-fight gate`**
   - Delete `Gate` and the wait/release block.
   - Verify no other caller of `TickFight` or `Step` relies on it.
3. **`refactor(atlas): own swings in the intent executor`**
   - Replace `_ = Run` with `ExecutorFor(...).Start`.
   - Run the full AI suite and `AtlasBossDriveTests`.
4. **`docs(actor-runtime): record the Atlas host evidence`**
   - Fill evidence; update the stage status.

Do not combine the binding change and the executor change: if a late joiner breaks, it must be
obvious which commit caused it.

## Parity contract

- All 15 subclasses keep their `Act`, `Intermission`, `Ticks`, `OnCleanup`, `OnStop`, shield and
  effect code untouched.
- `LifePhaseGate` thresholds and intermission entry/exit are unchanged.
- `Bind` still shows the bar exactly once per player; `Watchers`/`All` recipients and packet order
  are unchanged.
- One `Step` per fight per area frame; no duplicate action generations.
- `MonsterSwing` contact and `MonsterAreaContact` timing unchanged.
- Sirus fallback selection unchanged.
- The host pass runs after the ordinary AI pass; fight action deadlines are absolute, so a skipped
  frame catches up without drift.

## Tests and evidence

Automated:

- `tests/GameServer.Gateway.Tests/AtlasBossDriveTests.cs` must stay green; it drives `Bind`/`Step`
  directly and catches a broken swing path.
- `MonsterControllerTests` must stay green; the registry predicates are unchanged.
- AI suite and Gateway suite.
- Optional one new test only if the harness can build two players in one area: assert both are in
  `Watchers()` after one bind pass. Otherwise live co-op is the evidence.

Live, real client:

- **Shaper/Elder**: first swing on the wire, phase thresholds, intermission shield, add waves,
  death cleanup.
- **Sirus**: arena entry, storms, forms, both the static and Atlas paths; confirm no duplicate
  action and no double bar.
- **Maven / Eater / Exarch / Black Star / Infinite Hunger**: at least one full phase and one
  intermission each; memory bosses as time allows.
- **Co-op**: player A starts the fight; player B enters after the first phase. B receives the bar,
  the shield/effects, and both take damage. A leaves; the fight idles, then cleans up; A returns
  and the fight resumes cleanly.
- **Hot reload** mid-fight: fights reset via the `Store` lifetime, no stale `Gate`/task, re-entry
  creates a fresh fight.
- `Game_TRACE=ai`: `host=` increments; `started/completed/rejected/cancelled/active` invariant
  stays `ok`; no rejected swing from a scripted boss.

## Research notes

- [Parallel Change](https://martinfowler.com/bliki/ParallelChange.html) - expand/migrate/contract
  the host and the old `AreaTick`; do not leave both owners live.
- [Update Method](https://gameprogrammingpatterns.com/update-method.html) - bind every viewer, then
  one step per fight; update order is observable.
- [Keep async methods alive](https://learn.microsoft.com/en-us/dotnet/standard/asynchronous-programming-patterns/keep-async-methods-alive)
  - `_ = Run(...)` is the exact lifetime bug this stage removes.
- [Task exception handling](https://learn.microsoft.com/en-us/dotnet/standard/asynchronous-programming-patterns/task-exception-handling)
  - scripted swings must be observed and logged, not finalized as unobserved tasks.
- [Single Writer Principle](https://mechanical-sympathy.blogspot.com/2011/09/single-writer-principle.html)
  - the host/executor owns the fight; `Gate` is not an ownership model.

The annotated versions and limits are in [RESEARCH.md](RESEARCH.md#async-ownership-cancellation-and-shutdown).

## Rollback

- Revert the host commit and restore `GameModule.cs:320`; the old per-player path works again.
- The gate removal and executor change are independent commits and can be reverted separately.
- No data or save migration.

## Risks and mitigations

| Risk | Mitigation |
|---|---|
| All 15 subclasses change at once | Only the base driver changes; subclasses are untouched; `AtlasBossDriveTests` + live matrix |
| A late joiner misses the bar/effects | Bind every `ActivePlayers` viewer before each step; co-op test |
| Binding a viewer twice | `AtlasBossFight.Bind` is idempotent (`bound` set); keep it |
| Host pass overlaps a fight step | One pass guard per area; remove `Gate` only after the host is the sole caller |
| Executor rejects a swing | `busyUntil` should prevent it; log and treat as a bug; do not start a second task |
| Sirus double model | Do not change selection in this stage; record observed path |
| Scan cost per area frame | One scan per area pass instead of one per player; measure `busy` before/after |

## Exit checklist

- [ ] No production `AreaTick` for `AtlasBosses.Tick`.
- [ ] `TickFight` binds all area viewers before the step.
- [ ] `AtlasBossFight.Gate` is gone.
- [ ] Scripted swings are executor-owned; invariant `ok`.
- [ ] `AtlasBossDriveTests` and the AI suite pass.
- [ ] Solo and co-op live evidence for Shaper/Elder/Sirus plus one more family.
- [ ] Hot reload verified.
- [ ] Sirus path recorded.
- [ ] [PLAN.md](PLAN.md) stage status updated.

## References

- [PLAN.md](PLAN.md), [00-context.md](00-context.md), [01](01-area-controller-host.md)
- [04-static-encounter-batches.md](04-static-encounter-batches.md)
- `Modules/Core/Game/Monster/AtlasBossFight.cs`
- `Modules/Core/Game/Monster/AtlasBosses.cs`
- `Modules/Core/Game/Monster/MonsterControllers.cs`
- `Modules/Core/Game/Monster/IntentExecutor.cs`
- `Modules/Core/Game/GameModule.cs`
- `tests/GameServer.Gateway.Tests/AtlasBossDriveTests.cs`
- [dev/performance.md](../../dev/performance.md), [dev/live-testing.md](../../dev/live-testing.md)
