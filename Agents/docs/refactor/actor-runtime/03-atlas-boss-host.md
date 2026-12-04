# 03 - Atlas boss host (one base, fifteen subclasses)

Status: delivered (2026-12-04). Depends on [01](01-area-controller-host.md). Parent: [PLAN.md](PLAN.md).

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

Append the Atlas entry to the stage 3 pass (`AreaEncounterHost.cs`). `HasEncounter` is gone: the
host starts in every area and `AtlasBosses.Tick` scans once per area frame (the old path scanned
once per player per frame).

```csharp
static async Task StepEncounters(Player runner)
{
    switch (EncounterIn(runner))
    {
        case EncounterKind.Gruthkul: await GruthkulEncounter.HostStep(runner); break;
    }
    await AtlasBosses.Tick(runner);
}
```

Remove the `GameEvents.AreaTick.Add(id, GameEvents.Always(...AtlasBosses.Tick...))` registration
(`GameModule.cs:320`). Keep the cleanup, stat-source and `PlayerLeaving` registrations at `:395-397`.

`AtlasBosses.Tick` stays as the single area entry; its guards remain. It is called only by the host.

### 2. Bind every viewer, step once

`AtlasBosses.Tick` computes `ActivePlayers` once after its early exit and calls:

```csharp
await TickFight(player, id, monster, AreaTime(player), viewers);
```

`TickFight(player, id, monster, now, viewers = null)` creates the fight once, binds every viewer,
then steps only the view. `Bind` is idempotent (`bound`), and the creator is no longer pre-added to
`bound` in the constructor, so the first pass sends its bar; `players` is appended only once.

- A player who joins between frames is in `ActivePlayers` on the next pass and is bound before the
  next step.
- `viewers` is computed once per host pass.
- `IsMonsterRunner` remains a cheap safety net around `Step`.
- The Sirus fallback branch uses the same `TickFight` and binding.

### 3. Remove the per-fight gate

- `AtlasBossFight.Gate` is deleted; `TickFight` no longer waits/releases.
- The host pass never overlaps itself, so one `Step` per fight is guaranteed.
- `TickFight` remains internal and single-owner; tests may call it, production may not add a second
  path.
- `AtlasBossController.Tick` is removed; the scan calls `TickFight` directly, and the controller
  keeps `Matches`/`SkillsFor`.

### 4. Executor-owned swings

`SwingWith` no longer fire-and-forgets. It supersedes the previous clip and starts the new one on
the area executor:

```csharp
int action = boss.ActionGeneration + 1;
var executor = ExecutorFor(player.Area);
executor.CancelOwned(boss);
if (!executor.Start(boss, action, () =>
    {
        boss.ActionGeneration = action;
        busyUntil = Math.Max(busyUntil, now) + attack.Seconds + 0.2;
        return Run(player, action, attack, area, radius, effect);
    }))
    log rejected;
```

- `CancelOwned` + `Start` keeps the old "newest action owns the body" rule and lets
  `SirusFight.Ticks` queue several blasts in one step without `Start` rejecting all but the first.
- The mutations happen inside the accepted task; a rejected start does not extend `busyUntil` and
  is logged as a bug.
- `Run` still catches its exceptions. `Stop` cancels the body's executor slot and clears
  `players`/`bound`; the cancel uses the fight's creation area, not a transferred player's current
  area.
- `Effect`, `Move`, `Teleport` and `Hit` remain awaited by `Step`.

### 5. Sirus

`AtlasBosses.Tick` keeps the old scan fallback for Sirus actors and excludes `Sirus.Body`/`Throne`
inside `AtlasExilesBoss5`. Recorded live: in that area the static `Sirus.Fight`
(`GameEvents.InArea(Sirus.Area, Sirus.Tick)`, `GameModule.cs:182`) owns the encounter; the Atlas
scan creates no fight for it (`host` increments, `started=0`). `SirusFight` is only the
`CreateFight` path for the Gauntlet/Standalone/Mirage varieties. Do not unify them in this stage.

## Work plan and commits

1. **`refactor(atlas): bind all viewers and step once per area`** (`a10bf5e26`)
   - Host entry, remove the `AreaTick` registration, bind every viewer, keep `Gate` for one commit.
2. **`refactor(atlas): remove the per-fight gate`** (`d5c3c3aa7`)
   - Delete `Gate` and the wait/release.
3. **`refactor(atlas): own swings in the intent executor`** (`baa5eddb9`)
   - Cancel-and-replace in `SwingWith`; `Stop` cancels the body and clears viewers.
4. **`fix(atlas): show the creator's bar on the first bind`** (`974c2bb1d`)
   - The constructor no longer pre-adds the creator to `bound`.
5. **`fix(atlas): bind one viewer entry and stop in the fight's area`** (`f32433cf6`)
   - `players.Contains` before append; `Stop` reads under the lock and uses the creation area.
6. **`docs(actor-runtime): record the Atlas host evidence`**
   - Fill evidence; update the stage status.

The binding and executor changes are separate commits; a failed late-joiner test can be reverted
without losing the executor ownership.

## Evidence

Stage 3, 2026-12-04, local branch `refactor/actor-runtime-stage-1`.

Automated:

- Full Gateway stage gate: 1465 passed, 1 skipped
  (`PublishedGmCommandsTests.Published_mod_sends_position_and_death_screen`), 0 failed.
- `AtlasBossDriveTests`, the model/host tests and the focused controller set pass.
- New two-player test: not added; live co-op was used instead.

Live, solo, `Game_TRACE=ai`:

- Shaper (`MapWorldsShapersRealm`): one `fight started`; kit `ShaperMelee 0x4000`,
  attacks `0x4001`-`0x4004`, area skill `0x4003`; executor
  `started=14 completed=14 rejected=0 cancelled=0 active=0 invariant=ok`.
- Elder (`MapWorldsElderArena`): one `fight started`; attack `0x4011`.
- Maven (`MavenBoss`): one `fight started`; attacks `0x4080`, `0x4081`, `0x4084` and the Maven
  projectile; executor `started=47 completed=46 active=1` at the sample (invariant holds).
- Sirus (`AtlasExilesBoss5`): static `[Sirus] laboratory arrival`/native skills own it; the Atlas
  scan creates no fight for Body/Throne (`host` increments, `started=0`). `SirusFight` remains for
  Gauntlet/Standalone/Mirage.

Co-op, `2_7_9`, party instance 4, one Atlas fight spawned in the instance:

- Both clients received the Shaper `boss_life_bar`; each action reached both connections once
  (`0x4000`-`0x4004`), one `fight started`, `started=1 completed=1 invariant=ok`.
- A left to town and returned (`transfer: joins party instance 4`); the fight resumed with both
  viewers, no duplicate fight and no duplicate action.
- The private arenas (`MapWorldsShapersRealm`) do not accept party travel through `/goto`; the
  co-op bind path was exercised on the same `ShaperFight` in a campaign instance instead.

Hot reload mid-fight: the Game module was rebuilt while the fight ran; a new `fight started`
appeared, the area runtime reset to `host=3`, and `started=5 completed=5 invariant=ok` with no
stale action.

Known pre-existing: on the frame a spawned/aggro boss first shows its bar, the ordinary AI pass and
`Bind` can both send the same `0x02bc` state update (two identical packets, idempotent). The bar is
delivered; this is not introduced by the host.

## Parity contract

- All 15 subclasses keep their `Act`, `Intermission`, `Ticks`, `OnCleanup`, `OnStop`, shield and
  effect code untouched.
- `LifePhaseGate` thresholds and intermission entry/exit are unchanged.
- `Bind` sends the bar to every viewer (the creator on the first bind, a late joiner on its first
  pass); a spawned/aggro boss may also get the ordinary AI state update on the same frame
  (pre-existing, idempotent). A viewer is appended to `players` once (`f32433cf6`).
- `Watchers`/`All` recipients and packet order are unchanged.
- One `Step` per fight per area frame (the host may skip a frame while the previous pass runs);
  no duplicate action generations.
- `MonsterSwing` contact and `MonsterAreaContact` timing unchanged.
- Sirus fallback selection unchanged; the static `Sirus.Fight` stays authoritative in
  `AtlasExilesBoss5`.
- The host pass runs after the ordinary AI pass is started; fight action deadlines are absolute, so
  a skipped frame catches up without drift.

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

- [x] No production `AreaTick` for `AtlasBosses.Tick`.
- [x] `TickFight` binds all area viewers before the step.
- [x] `AtlasBossFight.Gate` is gone.
- [x] Scripted swings are executor-owned; invariant `ok`.
- [x] `AtlasBossDriveTests` and the AI suite pass.
- [x] Solo and co-op live evidence for Shaper/Elder/Sirus plus one more family (Shaper, Elder,
      Sirus, Maven solo; co-op on the Shaper bind path in a party instance).
- [x] Hot reload verified for an Atlas fight.
- [x] Sirus path recorded.
- [x] [PLAN.md](PLAN.md) stage status updated.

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
