# Stage 5 — Controller registry

Status: Planned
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

_To be filled when the stage is complete._
