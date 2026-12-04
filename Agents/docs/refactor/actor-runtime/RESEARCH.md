# Actor runtime research pack

Short source list for the decisions in this folder. It is not a bibliography for its own sake and it
does not repeat the stage docs; it records which external idea backs which decision and where that
idea stops applying to LocalExile.

## How to use it

Read the stage doc first. Open only the section the stage names. The sources are named, not linked:
the project's docs scan treats new external hosts as review findings, and the short form keeps the
decision record while avoiding link rot.

## Stage map

- [01](01-area-controller-host.md): one area pass, one encounter owner (Game Loop, Update Method,
  Single Writer Principle).
- [02](02-shared-encounter-model.md): authored behavior stays authored (State, Game AI Pro's
  structural architecture, the boss-encounter model).
- [03](03-atlas-boss-host.md): one `AtlasBossFight` step per area; viewer binding is not ownership.
- [04](04-static-encounter-batches.md): one family per batch, adapter first, remove the old row in
  the same change (Strangler Fig, Branch by Abstraction, Parallel Change, Legacy Seam).
- [05](05-king-in-the-mists.md): the stored, cancellable long task (TAP, keep async methods alive,
  task cancellation, task exception handling, assembly unloadability).
- [06](06-encounter-contract.md): per-instance contract and registry; `Game` stays a facade
  (Legacy Seam, Branch by Abstraction).
- [07](07-final-validation.md): characterization, one-owner audit, and the final live/perf gate.

## Decisions backed by the pack

- Unify ownership/runtime, not behavior: authored `Fight.Step`/`AtlasBossFight`/King loop stay.
- One writer per action/body/encounter: gates and per-player ticks are multiple writers even when
  they look convenient.
- One area pass that never overlaps itself; a busy pass is skipped, not queued.
- New runtime types stay internal; `Game` and mod-visible types do not change.
- No ECS and no universal entity: `SpawnedMonster` remains the actor.

## Migration mechanics

- **Strangler Fig**: keep the old path callable while the new one is proven, then remove the
  transitional architecture in the same delivery.
- **Branch by Abstraction**: one seam, move clients to it, delete the old supplier. The host/contract
  is that seam; `StaticEncounterAdapter` was the temporary co-existence path and is gone.
- **Parallel Change**: expand, migrate, contract. A family's old `AreaTick`/`Gate` is removed in the
  same commit as its migration, so two owners never coexist.
- **Legacy Seam**: a seam that has to edit every boss is a rewrite. This refactor kept the authored
  classes unchanged.
- **Feature Flag**: temporary only. The migration had no permanent runtime switch.

## Runtime, update order and ownership

- **Game Loop**: fixed update, area time, no wall clock in authored decisions.
- **Update Method**: one update per object per frame; order is significant. The area pass runs the
  scheduler, the ordinary AI pass, then the encounter host.
- **Single Writer Principle**: the area frame owns the state it steps. Per-player ticks and per-fight
  gates were multiple writers; the host makes the owner explicit.

## Authored boss behavior and encounter direction

- **State**: small authored FSMs are fine; they are not a whole AI architecture. `LifePhaseGate`
  stays authoritative until a phase mirror is proven.
- **Game AI Pro, "Structural Architecture: Tricks of the Trade"**: hierarchy and modularity beat one
  god architecture; authored controllers can keep their own structure.
- **Boss encounter model (Siu/Butler/Zook)**: separate authored behavior, world state and encounter
  direction. The `IEncounter`/`EncounterContext` split follows that separation.

## Async ownership, cancellation and shutdown

- **TAP**: a stored `Task` is the handle; `_ = Run(...)` is a lifetime bug.
- **Keep async methods alive**: the King's fight is owned by `FightHost`, not started and forgotten.
- **Task cancellation**: module unload cancels the fight through one token; `ResetOnStop` clears the
  script flags and buffs so the next load starts clean.
- **Task exception handling**: the host observes the task; a failed or cancelled fight never
  finalizes unobserved.
- **Assembly unloadability**: no static task or static fight store may outlive the module; the host
  store and `RuleTable` cleanup are part of the ownership claim.

## Hot reload and unload

- **Assembly unloadability**: a reload must stop the old encounter before the module's types are
  released. The host's `CleanupEncounters`/`Stop` path is the proof; a stale task would pin the
  assembly and leave a second writer.

## Testing and behavior capture

- **Characterization Testing**: record what the current code does, including quirks, before moving
  ownership. The stage evidence tables and the live cast-packet comparisons are that record.
- **One-owner audit**: counters (`Passes`, `Skipped`, executor `Started == Completed + Cancelled +
  Active`, host `LastMs`/`PeakMs`) are observable, not guessed.

## MMO server and mob AI

- **TrinityCore**: per-creature `CreatureAI` plus `ScriptedAI`/`BossAI` on the same contract; a boss
  is an object with lifecycle hooks, not a global script.
- **AzerothCore SmartAI**: data first for the long tail; code only for complex bosses. This is why
  `06c` puts data and kits before a new encounter class.
- **EQEmu**: per-NPC state and hate lists in files split by domain; ownership is per creature.
- **EVE Online/Photon**: area/node ownership and handoff; one area is the simulation owner.
- **Overwatch ECS**: ECS works when the whole simulation is designed around it; it is not a drop-in
  and is explicitly not adopted here.
- **Game AI Pro, modular AI**: hybrid/modular AI beats one universal architecture; matching the
  contract to the execution model is expected.
- **Authenticity note**: these are design references, not proof of GGG's implementation. LocalExile
  behavior is accepted from live client evidence and its own tests.

### Applied in Stage 6

- Per-entity contract: TrinityCore/EQEmu.
- Data-first mobs: SmartAI.
- Facade split / no boss-specific `Game` members: Legacy Seam and Branch by Abstraction.
- No ECS: Overwatch and Bestia are whole-simulation choices.

## Not adopted

- ECS or a universal `Entity` (would rewrite every actor).
- One giant behavior class or one universal encounter interface with `Run` + `Step` + quests.
- A permanent feature switch or a second fight store.
- Moving authored timelines into `world.db` as part of this refactor.

## Keeping this pack current

Update the short note only when a decision or its limit changes. Do not add a full reading pack or
external links back to this folder; put durable subsystem behavior in the stage doc that owns it.
