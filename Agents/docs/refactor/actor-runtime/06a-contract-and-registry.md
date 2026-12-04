# 06a - Contract, context and registry

Concrete plan for [06-encounter-contract.md](06-encounter-contract.md). Status: planned.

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
    public required Player Runner { get; init; }
    public required GameArea Area { get; init; }
    public required InstanceState Instance { get; init; }
    public required double Now { get; init; }
    public required IReadOnlyList<Player> Viewers { get; init; }
    public required EncounterOutput Output { get; init; }
    public required BossCombat Combat { get; init; }
}

internal sealed record EncounterRegistration(string Area, string Name,
    Func<EncounterContext, IEncounter> Factory);
```

`EncounterOutput` and `BossCombat` are thin service groups (see
[06b](06b-game-facade-split.md)); in this commit they may simply delegate to today's `Game`
helpers, so no behavior moves yet.

### 2. Store

The host needs one live encounter per `(instance, registration name)`. Keep the store on the
existing `AreaEncounterRuntime` or a module-static `RuleTable<InstanceState, ...>`; either is fine
if it is dropped on unload.

```csharp
sealed class AreaEncounterRuntime
{
    public readonly EncounterPass Pass = new();
    public readonly Dictionary<string, IEncounter> Live = new(StringComparer.Ordinal);
}
```

- `Register` replaces the factory at the same `(Area, Name)` position, preserving packet order.
- On the first pass, create the encounter from the factory and store it.
- A repeated `Register` for the same area/name does **not** replace a live object; it replaces the
  factory for the next instance. Hot reload drops the old object through `Stop`.
- `Stop` all live objects when the area/module unloads.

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
            : runtime.Live[row.Name] = row.Factory(new EncounterContext { ... });

        foreach (var viewer in viewers)
            await encounter.Bind(viewer);

        await encounter.Step(runner, now);
    }
}
await AtlasBosses.Tick(runner);
```

- `Bind` for every viewer before the one `Step`, exactly as today.
- `Leaving` is routed from the existing `GameEvents.PlayerLeaving` to every live encounter of that
  instance; during the adapter phase the old per-class `Leaving` row may still exist, but it must be
  removed in the family migration commit.
- `Stop` on unload/reload; no `_ =` task.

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
- `AreaEncounterRuntime` is per area; a closed area must not leave encounters in a module-static
  table. If the store is `RuleTable<InstanceState, ...>`, remove the entry on area close.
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

## Read next

- [06b-game-facade-split.md](06b-game-facade-split.md) — where the context services come from.
- [06d-migration-batches.md](06d-migration-batches.md) — the order families move.
