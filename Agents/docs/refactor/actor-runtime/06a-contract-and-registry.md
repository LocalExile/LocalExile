# 06a - Contract, context and registry

Concrete plan for [06-encounter-contract.md](06-encounter-contract.md). Status: delivered.

> **Read first:** [PLAN.md](PLAN.md), [SESSION.md](SESSION.md), [06-encounter-contract.md](06-encounter-contract.md),
> [06b](06b-game-facade-split.md), [06d](06d-migration-batches.md), and
> [RESEARCH.md](RESEARCH.md#mmo-server-and-mob-ai). Do not open this file alone: the master plan
> explains why the contract exists.

## Goal

Add the contract behind the existing host without migrating any family yet:

- `IEncounter` + `EncounterContext`;
- `EncounterHost.Register(area, name, factory)`;
- a per-instance encounter store owned by the host;
- `StaticEncounterAdapter` so today's delegate rows produce identical behavior;
- tests that prove `Bind` → `Step` → `Leaving`/`Stop` ordering.

This commit must be behavior-neutral. If a log line changes, stop and fix the adapter.

## Current state to preserve

`AreaEncounterHost.cs` currently has:

```csharp
internal readonly record struct EncounterBinding(string Area, string Name,
    Func<Player, Task>? Bind, Func<Player, Task> Step);

static readonly Dictionary<string, List<EncounterBinding>> Bindings = new(StringComparer.Ordinal);
```

`StepEncounters` loops rows, calls `Bind` for every viewer, then `Step(runner)`. The pass owns the
runner and the frame. That loop is correct; the new contract only changes how a row is represented
and where the fight state lives.

## Design

### 1. Types

New file: `Modules/Core/Game/Monster/EncounterContract.cs` (or two files if it grows):

```csharp
internal interface IEncounter
{
    Task Bind(Player viewer);
    Task Step(Player runner, double now);
    Task Leaving(Player player);
    void Stop();
}

internal sealed class EncounterContext
{
    public required GameArea Area { get; init; }
    public required InstanceState Instance { get; init; }
    public required EncounterOutput Output { get; init; }
    public required BossCombat Combat { get; init; }
    public required EncounterMath Math { get; init; }
    public required EncounterRng Rng { get; init; }
}

internal sealed record EncounterRegistration(string Area, string Name,
    Func<EncounterContext, IEncounter> Factory);
```

`EncounterOutput`, `BossCombat` and `EncounterMath` are thin service groups (see
[06b](06b-game-facade-split.md)); in this commit they may simply delegate to today's `Game`
helpers, so no behavior moves yet. The context is created once per running instance and carries no
per-pass runner/time; `Step(runner, now)` receives those.

### 2. Store

The host needs one live encounter per `(GameArea, registration name)`. The existing
`AreaEncounterRuntime` is already per `GameArea`, so put the live objects there:

```csharp
sealed class AreaEncounterRuntime
{
    public readonly EncounterPass Pass = new();
    public readonly Dictionary<string, IEncounter> Live = new(StringComparer.Ordinal);
}
```

- `Register` replaces the factory at the same `(Area, Name)` position, preserving packet order.
- On the first pass, create the encounter from the factory and store it.
- `Register` does **not** replace a live object; it changes the factory for the next instance. Hot
  reload or an explicit `Stop` drops the old object.
- `Stop` all live objects when the module unloads or is reloaded.

### 3. Host loop

```csharp
var rows = RegistrationsFor(runner.Layout.Id);
if (rows.Count > 0)
{
    var viewers = ActivePlayers(runner);
    var now = AreaTime(runner);
    foreach (var row in rows)
    {
        var encounter = runtime.Live.TryGetValue(row.Name, out var live)
            ? live
            : runtime.Live[row.Name] = row.Factory(new EncounterContext
            {
                Area = runner.Area,
                Instance = runner.Instance,
                Output = output,
                Combat = combat,
                Math = math,
                Rng = rng,
            });

        foreach (var viewer in viewers)
            await encounter.Bind(viewer);

        await encounter.Step(runner, now);
    }
}
await AtlasBosses.Tick(runner);
```

- `Bind` for every viewer before the one `Step`, exactly as today.
- `Leaving` is routed from a single host `PlayerLeaving` registration to every live encounter of
  that area; during the adapter phase the old per-class `Leaving` row may still exist, but it must be
  removed in the family migration commit.
- `Stop` on module unload/reload; no `_ =` task.
- `AtlasBosses.Tick` stays until the Atlas family moves to an `IEncounter`; then remove this call to
  avoid a double step.
- A per-area close hook does not exist today. `AreaEncounterRuntime` is per `GameArea`; the pass task
  is stored and observed, so a closed area does not keep a running pass. If a migrated family owns a
  long-lived task, add one framework `AreaClosed`/`AreaFrames` callback that calls `Stop` for that
  area — do not rely on GC for a task.

### Host entry points

- `EncounterHost.Leaving(Player)` — one `GameEvents.PlayerLeaving` registration; calls `Leaving` on
  every live encounter of that area and drops nothing else.
- `EncounterHost.Stop(AreaEncounterRuntime)` — module cleanup/reload or an area-close hook; calls
  `Stop` on each live encounter and clears `Live`.
- `EncounterHost.StopAll()` — module cleanup across areas; the only path that must be registered with
  the module lifetime.
- `EncounterRng` is per area/instance and deterministic; never use `Random.Shared` inside an
  encounter.

### 4. Adapter

```csharp
internal sealed class StaticEncounterAdapter(
    Func<Player, Task>? bind,
    Func<Player, Task> step,
    Func<Player, Task>? leaving = null) : IEncounter
{
    public Task Bind(Player viewer) => bind?.Invoke(viewer) ?? Task.CompletedTask;
    public Task Step(Player runner, double now) => step(runner);
    public Task Leaving(Player player) => leaving?.Invoke(player) ?? Task.CompletedTask;
    public void Stop() { }
}
```

`BindEncounter(EncounterBinding)` becomes:

```csharp
Register(binding.Area, binding.Name,
    _ => new StaticEncounterAdapter(binding.Bind, binding.Step));
```

This keeps every existing family working while the object migration happens one family at a time.
The adapter has no `Stop` state; real encounters override it.

### 5. Cleanup and reload

- Register one host cleanup with the module lifetime (`lifetime.Own(...)`), calling `Stop` on every
  live encounter and clearing the store.
- `AreaEncounterRuntime` is per `GameArea`; a closed area leaves its runtime to the weak area table.
  The host pass task is stored and observed, so a closed area does not keep a running pass. If a
  migrated family owns a long-lived task, add one framework `AreaClosed`/`AreaFrames` callback that
  calls `Stop` for that area; do not rely on GC for a task.
- A hot reload rebuilds the registration table; old factories and live objects must be unreachable.
  Add a test or a trace counter if the existing host tests can observe it.

## Tests

Add to `tests/GameServer.Gateway.Tests/MonsterAi/AreaEncounterHostTests.cs` (or a sibling file):

1. **Order:** a fake encounter records `bind:<player>`, `step`, `leaving:<player>`, `stop`; the host
   calls `bind` for both viewers before exactly one `step`.
2. **Replace:** `Register(area, name)` twice; one row remains at the same position and the first
   factory is not called.
3. **One instance:** two consecutive passes create one encounter object for the same area/name.
4. **Stop:** the cleanup path calls `Stop` once and clears the store.
5. **Adapter parity:** `StaticEncounterAdapter` calls the old delegates in the same order as
   `StepEncounters` did.

No live area is needed; use the existing fake/area test harness.

Illustrative fixture (compiles once the 06a types land; the first test to add):

```csharp
sealed class FakeEncounter : IEncounter
{
    public readonly List<string> Calls = [];

    public Task Bind(Player viewer) { Calls.Add($"bind:{viewer.Id}"); return Task.CompletedTask; }
    public Task Step(Player runner, double now) { Calls.Add("step"); return Task.CompletedTask; }
    public Task Leaving(Player player) { Calls.Add($"leaving:{player.Id}"); return Task.CompletedTask; }
    public void Stop() => Calls.Add("stop");
}

[Fact]
public async Task Bind_runs_for_each_viewer_before_one_step()
{
    var fake = new FakeEncounter();
    await RunHostPass(factory: _ => fake, viewers: [first, second]);

    Assert.Equal([$"bind:{first.Id}", $"bind:{second.Id}", "step"], fake.Calls);
}
```

`RunHostPass` is the small harness helper in the same test class; it drives the pass with the fake
viewers and does not sleep. Add the mirror tests for `Leaving`/`Stop` and for `Register` replacement.

## Files

- `Modules/Core/Game/Monster/AreaEncounterHost.cs` — registration, store, loop, cleanup.
- `Modules/Core/Game/Monster/EncounterContract.cs` — new types.
- `Modules/Core/Game/Monster/Act6To8Encounters.cs`, `Act9To10Encounters.cs` — only the
  `BindEncounter` adapter path in this commit; no family migration.
- `tests/GameServer.Gateway.Tests/MonsterAi/AreaEncounterHostTests.cs` — tests.

## Commits

1. `feat(actor-runtime): add the encounter contract and registry`
   - types, store, registration, `StaticEncounterAdapter`, tests.
2. `test(actor-runtime): prove bind, step and stop ordering`
   - if kept separate from the implementation commit.

Rollback: revert both commits; the old `EncounterBinding` rows remain untouched.

## Acceptance

- Build and focused tests green.
- Full Gateway suite green (behavior-neutral).
- No family migrated yet; no `using static Game` change yet.
- A fake encounter proves `Bind` before `Step` and `Stop` on cleanup.
- Hot reload drops the live store; no duplicate `Step`.

## Implementation record (delivered)

Commit `2c8913104`. The contract lives in `Modules/Core/Game/Monster/EncounterContract.cs`.

- `IEncounter` is `Bind`/`Step`/`Leaving`/`Stop`; `EncounterRegistration` is the factory row and `StaticEncounterAdapter`
  forwards the old delegates. `EncounterContext` carries `Area`, `Instance` and `Rng`; its `Output`/`Combat`/`Math`
  services land with [06b](06b-game-facade-split.md) so this commit adds no empty service shells.
- The host API is on `Game` in `AreaEncounterHost.cs`: `RegisterEncounter`, `RegistrationsFor`,
  `RunEncounterRows`, `LiveEncounter`, `EncounterLeaving`, `StopEncounters`, `CleanupEncounters`. The live objects
  are `AreaEncounterRuntime.Live`, one per `(area instance, registration name)`. `BindEncounter(EncounterBinding)` is
  the adapter path and keeps the two registries unchanged in this commit.
- `GameModule.Load` owns `CleanupEncounters` and registers the single `EncounterLeaving` player-leaving route. The
  adapter's `Leaving` was a no-op during the migration; every family's old per-class row is now removed, and the
  transitional adapter itself is deleted.
- `EncounterRegistration.AllAreas` (`"*"`) runs a row in every area after that area's exact rows. The Atlas family
  uses it: its bosses appear in map and pinnacle arenas, so a fixed area list would drift from the data. The
  trailing `AtlasBosses.Tick` was removed in the same commit and the family's fights live in the `AtlasEncounters`
  object.
- Tests (`AreaEncounterHostTests`): pass guard, `Bind` for every viewer before one `Step`, register/replace in place
  and one live object across passes, stop/clear, adapter order.

Evidence: solution build Debug 0 warnings/0 errors; focused set 26/26; full Gateway on the commit tree **1471 passed,
1 skipped, 0 failed** (1472 total); Data 47/47, Core 568/568.

## Read next

- [06b-game-facade-split.md](06b-game-facade-split.md) — where the context services come from.
- [06d-migration-batches.md](06d-migration-batches.md) — the order families move.
