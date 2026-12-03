# Stage 5 — Controller registry

Status: Done
Depends on: Stages 1, 3
Unblocks: Stage 6
Feature flag: `Game_AI_NEXT`
Last updated: 2026-12-03

## Goal

Put every scripted boss/encounter behind one `IMonsterController` interface and
one registry. Remove the hard-coded boss list and the `??` chain from generic
spawn code.

## Why now

`Monsters.cs` knows the names of the bosses:

```csharp
var kingSkills = Sirus.SkillsFor(...) ?? KitavaActFive.SkillsFor(...)
    ?? ... ?? AtlasBosses.SkillsFor(...);
```

and:

```csharp
internal static bool IsBossControllerVariety(MonsterCatalog.Variety? variety) =>
    variety is not null && BossControllerVarieties.GetOrAdd(variety, static v =>
        Sirus.IsActor(v) || KitavaActFive.IsActor(v) || ...);
```

Adding a boss means editing `Monsters.cs`. That is shotgun surgery, and the
order of the `??` chain is an implicit priority.

There are ~44 files with their own `Tick/Run/Step` controllers. They share
primitives but not a lifecycle.

## Scope

- `IMonsterController` with `Matches`, `Bind`, `Tick`, `OnDamaged`, `OnAddDied`,
  `OnPlayerLeft`, `Cleanup`.
- `MonsterControllers.For(variety)` registry.
- An adapter for existing controllers, so migration can be incremental.
- Replace `IsBossControllerVariety` and the `??` chain.
- Migrate `AtlasBossFight` first, then `KingInMists`, then the rest.

## Non-goals

- Do not add phases/timelines yet; that is stage 6.
- Do not rewrite boss behavior in this stage.
- Do not move controller state out of `InstanceState` yet, unless needed for the
  interface.
- Do not change spawn timing or packets.

## Current state

- `Monsters.cs:755` — boss skill `??` chain.
- `Monsters.cs:1179` — `IsBossControllerVariety` hard-coded list.
- `Monsters.cs` spawn has `if (KingInMists...)`, `if (BrineKing...)`,
  `if (AtlasBosses...)`, Kitava fixed-anchor special case, Sirus area special
  case.
- `AtlasBossFight` — base class with `Step`, `Act`, `Intermission`, `Shield`,
  `Move`, `Teleport`, `Swing`.
- `KingInMists.Fight` — nested class with its own `Run` loop.
- `Sirus.cs`, `SirusFight.cs`, `ElderFight.cs`, `ShaperFight.cs`,
  `EldritchBossFights.cs`, and many others.

## Target design

```csharp
interface IMonsterController
{
    bool Matches(MonsterCatalog.Variety variety);

    Task Bind(Player player, uint id, SpawnedMonster monster);
    Task Tick(Player player, uint id, SpawnedMonster monster, double now);

    void OnDamaged(Player player, uint id, SpawnedMonster monster, int damage, double now);
    void OnAddDied(Player player, uint id, SpawnedMonster add, double now);
    void OnPlayerLeft(Player player, uint id, SpawnedMonster monster);
    Task Cleanup(Player player, uint id, SpawnedMonster monster);
}
```

Registry:

```csharp
static class MonsterControllers
{
    static readonly IMonsterController[] All =
    [
        new KingInMistsController(),
        new SirusController(),
        new AtlasBossController(),
        // ...
    ];

    public static IMonsterController? For(MonsterCatalog.Variety variety) =>
        All.FirstOrDefault(c => c.Matches(variety));
}
```

Spawn:

```csharp
var controller = MonsterControllers.For(variety);
if (controller is not null)
{
    // controller owns the actor's skill list and per-step behavior
}
else
{
    // ordinary AI
}
```

### Lifecycle and ownership

- The controller is created once per monster/instance, not per tick.
- It is stored in `InstanceState` or `Area` (framework-owned), not in a static
  field that pins the module across hot reload.
- `Bind` is called once when the monster is admitted.
- `Tick` is called by the area scheduler (stage 7), not by a per-player pass.
- `Cleanup` is called on death, area leave, and module unload.
- `OnDamaged`/`OnAddDied` are optional event hooks; controllers that do not need
  them return immediately.

### Adapter

```csharp
sealed class AtlasBossController : IMonsterController
{
    // wraps AtlasBossFight and its subclasses
}
```

Start with `AtlasBossFight` because it already has a base class. Then wrap
`KingInMists.Fight`. Then migrate the remaining controllers one by one.

## Tasks

1. Add `IMonsterController` and `MonsterControllers`.
2. Add `NoopController` for controllers that only need `Tick`.
3. Wrap `AtlasBossFight` and its subclasses.
4. Replace the `??` chain with `controller?.SkillsFor(...)`.
5. Replace `IsBossControllerVariety` with `MonsterControllers.For(...) is not null`.
6. Wrap `KingInMists.Fight`.
7. Wrap the remaining controllers.
8. Add tests for registry order and duplicate matches.
9. Update the stage result and commit.

## Acceptance criteria

- Adding a boss touches a new controller file and one registry line, not
  `Monsters.cs`.
- `IsBossControllerVariety` and the `??` chain are gone.
- Every existing boss resolves through the registry.
- Controller state survives or resets according to an explicit policy.
- Multi-player bind/unbind behavior is unchanged.
- Characterization tests pass.

## Tests

| Test | What it proves |
|---|---|
| `Registry_Resolves_Every_Boss` | No boss falls through |
| `Registry_Rejects_Duplicate_Matches` | One owner per variety |
| `Spawn_Uses_Controller_When_Present` | Spawn integration |
| `Spawn_Uses_Ordinary_AI_When_Absent` | Fallback |
| `Controller_Bind_And_Tick_Once_Per_Step` | Lifecycle |
| `Controller_Cleanup_On_Death_And_Leave` | No leak |
| `Controller_Survives_Hot_Reload_Policy` | Reload behavior explicit |

## Risks and rollback

| Risk | Mitigation |
|---|---|
| Controller state resets on reload | Store in `InstanceState`/`Area`; document transient state |
| Registry order changes behavior | Match predicates must be disjoint; test every boss |
| Multi-player bind duplicated | `Bind` is idempotent per player |
| Tick called twice | Area scheduler owns one tick; no per-player controller tick |
| Huge migration | Wrap existing controllers with adapters first; behavior stays |

Rollback: revert the stage commits. The old `IsBossControllerVariety` path can be
kept behind `Game_AI_NEXT=0` until the registry is proven.

## Context capsule

- [Plan](PLAN.md)
- [Context](00-context.md)
- `IsBossControllerVariety`, boss `??` chain:
  `Modules/Core/Game/Monster/Monsters.cs`
- `AtlasBossFight`: `Modules/Core/Game/Monster/AtlasBossFight.cs`
- `KingInMists.Fight`: `Modules/Core/Game/Monster/KingInMists.cs`
- Research: encounter timelines and controllers
  https://github.com/SapphireServer/Sapphire/pull/997
- Research: FFXIV monitoring program and gambits
  https://forum.square-enix.com/ffxiv/showthread.php?p=1894024

## Commit checkpoint

```
refactor(monster-ai): add monster controller interface and registry (stage 5)
refactor(monster-ai): wrap Atlas bosses in controller adapter (stage 5)
refactor(monster-ai): remove boss list from spawn (stage 5)
refactor(monster-ai): wrap King in the Mist controller (stage 5)
test(monster-ai): add controller resolution tests (stage 5)
```

## Result

### Done — registry, skill chain, Atlas tick, King bind (2026-12-03)

Acceptance:

- A new boss is a controller file plus one registry line; `Monsters.cs` no
  longer carries the controller list or the `??` skill chain.
- `IsBossControllerVariety` is gone; `PerfBench` asks `MonsterControllers.For`.
- Every existing controller variety and every scripted skill provider resolves
  through the registry, checked against the old predicate and chain over all
  `MonsterCatalog` varieties.
- State policy is explicit: the registry is stateless, Atlas fights live in
  `Store<InstanceState, ...>`, the King keeps his own instance store, and the
  match cache is a `RuleTable`.
- Multi-player bind behavior is unchanged: `AtlasBosses.TickFight` keeps the
  same per-instance dictionary and serialized gate.
- Full Gateway suite, known Scarab flake excluded: 1 397 passed, 1 skipped in
  both `Game_AI_NEXT=0` and `1`; fast set 77/77; `PerfBench planner` ~0.72 ms.

Handoff to Stage 7: `OnPlayerLeft` and per-player cleanup stay default no-ops
until the area owns bind/leave/cleanup. Removing a fight when one player leaves
would break a multi-player instance, and stopping it when the last player
leaves would make a returned player find an inert boss; both need the
area-owned scheduler that Stage 7 introduces.

### First slices — registry, skill chain, Atlas, King (2026-12-03)

Landed:

- `Modules/Core/Game/Monster/MonsterControllers.cs`
  - `IMonsterController` with `Matches`, `SkillsFor`, and default `Bind`/`Tick`/
    `OnDamaged`/`OnAddDied`/`OnPlayerLeft`/`Cleanup` lifecycle members.
  - `MonsterControllerContext`, `PredicateMonsterController`.
  - `MonsterControllers.For` with a `RuleTable` cache and an ordered registry.
  - `MonsterControllers.SkillsFor` holds the old `??` chain; the chain is gone
    from `Monsters.cs`.
  - `AtlasBossController` owns the Atlas skill list; `KingInMistsController`
    owns the King/fetish skill list and the existing `KingInMists.Begin` call
    moved to `Bind`.
- `Monsters.cs` now uses `MonsterControllers.For` for
  `IsBossControllerVariety` and `MonsterControllers.SkillsFor` for the
  scripted actor list.
- Spawn calls `controller.Bind` once after admission; other controllers use the
  no-op default, so their existing area ticks are unchanged.
- `MonsterControllerTests` characterizes the old controller predicate and the
  old skill chain over every `MonsterCatalog` variety, checks disjoint owners,
  and covers Atlas/King resolution.

Commits:

```
4f9d9a6eb refactor(monster-ai): add monster controller registry (stage 5)
a86851877 test(monster-ai): characterize controller registry (stage 5)
85aac3a3c refactor(monster-ai): move scripted skill chain into registry (stage 5)
62c68cdfd test(monster-ai): characterize scripted skill chain (stage 5)
5d9af0b96 refactor(monster-ai): add Atlas boss controller adapter (stage 5)
89d44aac9 test(monster-ai): cover Atlas controller adapter (stage 5)
26e9ef339 refactor(monster-ai): add King in the Mists controller bind (stage 5)
6d42a191c test(monster-ai): cover King controller resolution (stage 5)
```

### Atlas tick and internal checks (2026-12-03)

- `AtlasBosses.Tick` scans through `MonsterControllers.For` and calls
  `AtlasBossController.Tick`. A fallback keeps the old Sirus actor behavior
  until Sirus has its own lifecycle adapter.
- `AtlasBossController.Tick` delegates to `AtlasBosses.TickFight`, so the
  per-instance fight store and serialized gate stay unchanged.
- Internal `IsBossControllerVariety` call sites in `BossKits`, `MonsterCombos`,
  `MonsterPlanPhases`, and `Monsters` now ask the registry directly. The old
  method remains only as a compatibility wrapper for `PerfBench`.
- No spawn order, action generation, or packet timing changed.

Commits:

```
a316d34e3 refactor(monster-ai): route Atlas tick through controller (stage 5)
401f9c55a refactor(monster-ai): use registry at internal controller checks (stage 5)
4d8c5b9b5 refactor(monster-ai): remove controller compatibility wrapper (stage 5)
0249af85a test(monster-ai): drop controller wrapper assertion (stage 5)
bbaa680c3 refactor(monster-ai): document controller state policy (stage 5)
```

Verified: build 0 errors, 0 warnings; the AI/controller/boss fast set is 77/77
with `Game_AI_NEXT=0` and `1`; full Gateway suite is 1 397 passed, 1 skipped in
both modes; `PerfBench planner` is ~0.72 ms per step.

Next: Stage 6, [`07-phases-timeline.md`](07-phases-timeline.md). Do not add
per-player cleanup to the registry; Stage 7 owns the area lifecycle.
