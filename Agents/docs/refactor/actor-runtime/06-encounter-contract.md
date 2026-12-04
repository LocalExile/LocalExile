# 06 - Encounter contract and Game facade

Status: delivered (all in-scope families; Stage 7 is the final gate). Depends on [05-king-in-the-mists.md](05-king-in-the-mists.md). Parent:
[PLAN.md](PLAN.md).

> **Read first, before changing code:** [PLAN.md](PLAN.md), [SESSION.md](SESSION.md),
> [00-context.md](00-context.md), [05-king-in-the-mists.md](05-king-in-the-mists.md), and
> [RESEARCH.md](RESEARCH.md#mmo-server-and-mob-ai). Then open only the concrete plan you are
> executing: [06a](06a-contract-and-registry.md), [06b](06b-game-facade-split.md),
> [06c](06c-mob-authoring.md), [06d](06d-migration-batches.md).
>
> Do not start this stage while [05](05-king-in-the-mists.md) has no recorded evidence. King is the
> first real consumer of host-owned lifecycle and cancellation; the contract may be shaped around
> its `FightHost`, and King is not forced into the area table if it does not fit.

## Goal

Give authored encounters a **per-instance object, a narrow context, and a registration factory**,
so new bosses do not add members or static state to `Game`, and a family can be migrated without
rewriting its behavior.

This stage changes **where code lives and who owns it**, not what the boss does. Packets, phases,
timing, drops, quest flags and the public `Game` API stay unchanged.

The output is:

- one `IEncounter` per running encounter instance;
- one `EncounterContext` with the area, instance and services the encounter needs;
- `EncounterHost.Register(area, name, factory)` instead of static delegate rows;
- a thin `BossEncounter` base only where it removes duplication, never a god base;
- `MonsterKit` + `MonsterKitHooks` as the mob-authoring contract, with no ECS and no second
  SmartAI-like DSL;
- `Game` reduced to a facade and composition root, not a place where a boss adds fields.

## Non-goals

- No ECS, no universal `Entity`, no `Entity.Update()` for every actor.
- No behavior rewrite: `Fight.Step`, `AtlasBossFight` subclasses and the King loop keep their
  authored code.
- No packet, lockstep, save or data migration.
- No new public `Game` signature; mod-visible methods stay callable through adapters.
- No content, balance or AI tuning.
- No "one base class for mobs and bosses". Mobs stay data-first; the shared contract is the
  action/executor layer, not inheritance.

### Why not one actor base for mobs and bosses

- A normal mob is data-driven and reactive: `MonsterKit` chooses a skill by range/cooldown; the
  scheduler runs many bodies per tick. A boss is stateful and authored: phases, a bar, gates,
  intermissions and a packet order.
- A single `Actor` base with `Update()` either gives every mob the boss lifecycle (fight state,
  `Bind`, phases) or flattens the boss into one action per tick. Both lose the behavior we must
  preserve.
- The shared contract is **execution**: one action per body through `IntentExecutor`, one area time,
  one owner. Inheritance is the wrong axis; composition/registration is the right one.
- This is the same split mature servers use: data-driven creature AI for the long tail, scripted
  boss classes with lifecycle hooks, and an instance/encounter layer above both.

## Starting state (verified 2026-12-04, after Stage 4)

- `AreaEncounterHost` already runs one async pass per area and owns the runner.
- `EncounterBinding(Area, Name, Bind?, Step)` is a static delegate row; static `*Encounter` classes
  still hold `RuleTable<InstanceState, Fight>`, their own `Gate` history and `using static Game`.
- `Act6To8Encounters.Register` and `Act9To10Encounters.Register` register rows and lifecycle hooks
  from the module, which is the right registration point.
- `MonsterKit`, `MonsterKitHooks`, `MonsterAiPass`, `AreaAiScheduler` and `IntentExecutor` already
  provide the data-driven/reactive mob path.
- `IMonsterController` is mostly a variety-exclusion list; several lifecycle hooks have no callers.
- `Game` is a large static partial facade; encounter files depend on it wholesale.
- Stage 4 removed the migrated `AreaTick` rows and per-fight gates; Stage 5 is the remaining
  hand-written long task.

## Target shape

```text
GameArea (one instance)
├─ ActorRuntime
│  ├─ AreaAiScheduler          ordinary monster think clock
│  ├─ IntentExecutor           one active action per body
│  ├─ AreaEncounterHost        one async pass per area frame
│  │   ├─ EncounterContext     area, instance, services
│  │   ├─ IEncounter.Bind      per-viewer gates/doors/exposures
│  │   └─ IEncounter.Step      one authored step per area frame
│  ├─ AtlasBosses              same pass, family dispatch
│  └─ KingInMists              host-owned task, cancellation, reload
├─ Monsters                    SpawnedMonster + MonsterBrain (no ECS)
└─ Presentation / AreaDelta    per-viewer bars, markers, effects
```

The host is the only production caller of `Step`. `Bind` runs for every active viewer before that
step. `Leaving` and `Stop` are the only lifecycle exits.

## Contracts

### `IEncounter`

```csharp
internal interface IEncounter
{
    Task Bind(Player viewer);
    Task Step(Player runner, double now);
    Task Leaving(Player player);
    void Stop();
}
```

- `Bind` is per viewer and idempotent: gates, doors, exposures, private actors. It must not reset
  phases, timelines or the fight's start time.
- `Step` is the one simulation step for the instance. It uses `AreaTime`, never wall time.
- `Leaving` is per player and mirrors today's `Leaving` cleanup.
- `Stop` is called on module unload/reload and explicit host replacement; it stops tasks and clears
  references. A per-area close hook does not exist today; if a migrated family owns a long task,
  add one framework hook (see [06a](06a-contract-and-registry.md)).

### `EncounterContext`

A narrow object passed to the factory; it replaces `using static Game` in encounter files. It is
created once per running instance and carries only stable services; the per-pass runner and time
are `Step` parameters, so the context never holds a stale frame.

```csharp
internal sealed class EncounterContext
{
    public GameArea Area { get; }
    public InstanceState Instance { get; }
    public EncounterRng Rng { get; }
    public EncounterOutput Output { get; }   // SendWorldRecord, bars, effects
    public BossCombat Combat { get; }        // CastAction, SpawnAdd, ResolveHits, hazards
    public EncounterMath Math { get; }       // damage packets, distance, ring/walkable helpers
}
```

Rules:

- The context exposes **services**, not a copy of `Game`. Add a service only when a migrated family
  consumes it.
- Boss-specific helpers must not become context members. Shared combat math goes to
  `BossCombat`/`EncounterMath`; presentation goes to `EncounterOutput`.
- If the context starts to become a god object, split it by consumer, not by boss.
- `ActivePlayers` is read through `Output` when a step needs the viewer list; `Bind` already receives
  one viewer at a time.

### Host registration

```csharp
host.Register("2_7_5_map", "Maligaro", ctx => new MaligaroEncounter(ctx));
```

- The host creates one encounter object per running instance and registration name.
- A repeated `Register` for the same `(Area, Name)` replaces the factory, not the live instance;
  hot reload drops the old objects through `Stop`.
- The host owns the per-instance store and calls `Bind` for every viewer, then `Step` once.

### `BossEncounter` (optional, thin)

```csharp
internal abstract class BossEncounter(EncounterContext context) : IEncounter
{
    protected EncounterContext Context { get; } = context;
    public virtual Task Bind(Player viewer) => Task.CompletedTask;
    public abstract Task Step(Player runner, double now);
    public virtual Task Leaving(Player player) => Task.CompletedTask;
    public virtual void Stop() { }
}
```

Only lifecycle forwarding. If a base starts to collect phases, spells, adds and packets, it has
become the god class this stage exists to avoid; keep those in the authored fight.

## Mapping from today

| Today | Target |
|---|---|
| `EncounterBinding(Area, Name, Bind?, Step)` | `EncounterRegistration(Area, Name, Factory)` |
| `static RuleTable<InstanceState, Fight>` in each class | fight state is a field of the `IEncounter` instance; host owns the instance store |
| `using static Game` in `*Encounter.cs` | `EncounterContext` services |
| `public static class MaligaroSanctumEncounter` | `sealed class MaligaroEncounter : IEncounter` |
| `Fight.Gate` | host pass is the only writer |
| `Act6To8Encounters.Register` delegate rows | same module registration, factory rows |
| `MonsterKit` + `MonsterKitHooks` | unchanged, documented as the mob contract |
| `IMonsterController` with dead hooks | keep `Matches`/`Bind`; delete or wire each other hook |
| `Game` partial helper soup | `Game` facade + `EncounterContext`/`BossCombat`/`EncounterOutput` |

## Migration strategy

1. **Pilot in Stage 5.** King is the first consumer of the **host-owned task/lifecycle** pattern
   (cancellation and reload). If Stage 5's `FightHost` fits `IEncounter`, use it as the pilot; if
   King is not an area-table encounter, keep its `FightHost` and record the exception. Do not force
   King into the area encounter table just to have a pilot.
2. **Add the contract and a `StaticEncounterAdapter`.** The adapter wraps today's
   `Bind`/`Step` delegates so every family can move without behavior change.
3. **Migrate one family per commit:** Act 6, Act 7, Act 8, Act 9, Act 10, Atlas; King only if it is
   an area encounter. In each family: adapter first, then object/context, then delete the static
   store/gate/`using static Game`.
4. **Split `Game` after the first family proves the context.** Keep public wrappers for mods.
5. **Audit mobs.** `MonsterKit`/`MonsterKitHooks` stay; code-only mobs get a small adapter only if a
   real consumer appears. Delete dead `IMonsterController` members in Stage 7.
6. **Re-run the full matrix in Stage 7.** The contract stage is not "done" on a focused suite alone.

Family order and per-family evidence are in [06d-migration-batches.md](06d-migration-batches.md).

## Lifecycle, hot reload and mod API

- `Stop` runs on module unload/reload and explicit replacement; no `_ =` task survives it.
- The registry and factories are module-static and die with the assembly; the host store is
  per-instance and is dropped on `Stop`.
- `Leaving` stays the per-player exit; `CleanupOnUnload` becomes the host's `Stop` call.
- Public `Game` methods used by mods remain; the new contract is an internal seam with public
  adapters only where a mod needs it. `mod-compat` must stay green.

## Tests and evidence

Automated:

- A fake `IEncounter` records `Bind(viewer)`, `Step`, `Leaving`, `Stop`; the host calls `Bind` for
  every viewer before one `Step`, and a second pass skips while busy.
- `Register` replaces the factory by `(Area, Name)` and never creates two live instances for one
  area/name.
- `StaticEncounterAdapter` produces the same call order as today's rows.
- `AreaEncounterHostTests`, `MonsterControllerTests`, `CampaignActs6To10ParityTests`, `BossKitsTests`
  stay green.
- `mod-compat`: 9 published mods, 0 missing references.
- Full Data/Core/Gateway/AI matrix in Stage 7.

Live, one family at a time:

- Solo: one controller/step, existing cast cadence, kill/cleanup.
- Co-op: second viewer gets `Bind`, one cast per action, bars/markers.
- Hot reload: old encounter `Stop`, new registration, no stale task, no duplicate step.
- `Leaving`: per-player state clears; fight continues or idles as before.

## Work plan and commits

1. `feat(actor-runtime): add the encounter contract and registry`
   - `IEncounter`, `EncounterContext`, factory registration, per-instance store, host loop.
   - `StaticEncounterAdapter`; one fake-encounter test.
2. `refactor(encounters): adapt the static encounters to the contract`
   - Wrap the existing rows; behavior must be identical. No family migration yet.
3. One commit per family:
   - `refactor(act6): make the encounters instance objects`
   - `refactor(act7): ...` ... `refactor(act10): ...`
   - `refactor(atlas): ...`
   - `refactor(king): ...`
   Each commit moves one family to `IEncounter`, removes its static store/gate and its
   `using static Game`.
4. `refactor(game): move encounter helpers into the context`
   - `BossCombat`, `EncounterOutput`, `EncounterMath`; `Game` wrappers only where public.
5. `chore(actor-runtime): audit the mob and controller seams`
   - `MonsterKit`/`MonsterKitHooks` documented as the data contract; dead `IMonsterController`
     members listed for Stage 7.
6. `docs(actor-runtime): record the contract evidence`.

Do not combine a family migration with a `Game` split in one commit. Do not leave two owners during
the transition.

## Risks and mitigations

| Risk | Mitigation |
|---|---|
| Public `Game` API breaks a mod | Keep wrappers; run `mod-compat`; new types internal |
| Packet order changes | Migrate family by family behind the adapter; compare logs |
| Two owners during migration | Adapter is the only path; remove the old static row in the same commit |
| Context becomes a god object | Services only for real consumers; split by consumer |
| Hot reload leaves a stale encounter | `Stop` on reload; registry drops old factories/instances; test it |
| Over-abstraction | Base has only `Bind`/`Step`/`Leaving`/`Stop`; no universal actor |
| Static mob behavior drift | Keep `MonsterKit`/hooks; no new DSL until a consumer needs it |
| King is migrated twice | Stage 5 `FightHost` or Stage 6 `IEncounter`, never both; record the exception if King is not an area encounter |

## Exit checklist

- [x] Every migrated encounter is an `IEncounter` instance created by a registered factory.
- [x] No `using static Game` in a migrated `*Encounter.cs`.
- [x] No static `RuleTable<InstanceState, ...>` or `Fight.Gate` in a migrated class.
- [x] `Game` has no new boss-specific member; public wrappers unchanged.
- [x] `Bind` runs for every viewer before one `Step`.
- [x] `Stop`/`Leaving`/hot reload verified on at least one family per act.
- [x] Mob authoring is documented as data (`MonsterKit`) + hooks; no ECS/SmartAI clone.
- [x] `mod-compat` green.
- [ ] Stage 7 full matrix green.

## References

- [PLAN.md](PLAN.md), [SESSION.md](SESSION.md), [00-context.md](00-context.md)
- [05-king-in-the-mists.md](05-king-in-the-mists.md)
- [07-final-validation.md](07-final-validation.md)
- [06a-contract-and-registry.md](06a-contract-and-registry.md)
- [06b-game-facade-split.md](06b-game-facade-split.md)
- [06c-mob-authoring.md](06c-mob-authoring.md)
- [06d-migration-batches.md](06d-migration-batches.md)
- `Modules/Core/Game/Monster/AreaEncounterHost.cs`
- `Modules/Core/Game/Monster/Act6To8Encounters.cs`, `Act9To10Encounters.cs`
- `Modules/Core/Game/Monster/MonsterControllers.cs`, `MonsterKits.cs`, `MonsterKitHooks.cs`

## Research notes

The full source list and authenticity notes are in
[RESEARCH.md](RESEARCH.md#mmo-server-and-mob-ai). Short version:

- **TrinityCore `CreatureAI`/`ScriptedAI`/`BossAI`/`SmartAI`** (primary code): AI is a per-creature
  object with lifecycle hooks; bosses add `EventMap`/`TaskScheduler`/`SummonList`; most creatures
  use data-driven `SmartAI`. This is the main argument for `IEncounter` + registration and against a
  static `Game` dumping ground.
- **AzerothCore SmartAI docs** (project docs): data-driven event/action/target for the long tail;
  C++ only for complex bosses. Supports `MonsterKit`/`MonsterKitHooks` first, code last.
- **EQEmu** (primary code): per-NPC AI/hate list, separate `zone/npc.cpp`/`mob.cpp`; supports
  per-entity state instead of a global facade.
- **Photon MMO backend** (company engineering blog): zone/node ownership, handoff; supports the
  area-owned pass.
- **EVE Online GDC** (primary talk) + HighScalability (secondary): single shard, tasklets,
  area ownership; not a mob-AI template.
- **Overwatch GDC 2017 ECS** (primary talk): ECS works when the whole simulation is designed around
  it; not a reason to rewrite a parity server.
- **Game AI Pro** (book chapters): modular AI, data-driven behavior trees, utility, MMO pathfinding;
  supports hybrid architectures, not one universal actor.
- **Bestia MMO docs** (secondary; direct page currently 404): ECS + GOAP/BT, `AiAgent` per NPC,
  detail tiers. Useful as a boundary, not a drop-in.

Decision: take per-entity ownership, registration, lifecycle and data-first mobs; do **not** take
ECS/GOAP, a universal `Entity`, or a second SmartAI DSL.
