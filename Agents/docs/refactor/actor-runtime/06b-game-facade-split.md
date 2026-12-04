# 06b - Game facade split

Concrete plan for [06-encounter-contract.md](06-encounter-contract.md). Status: delivered (Act 6 is the
pilot; later families reuse the services).

> **Read first:** [PLAN.md](PLAN.md), [SESSION.md](SESSION.md), [06-encounter-contract.md](06-encounter-contract.md),
> [06a](06a-contract-and-registry.md), [06c](06c-mob-authoring.md), and
> [RESEARCH.md](RESEARCH.md#mmo-server-and-mob-ai). This file only explains where the context's
> services come from; it is not a second architecture.

## Goal

Stop encounter code from depending on the whole `Game` static facade. `Game` becomes the
composition root/facade; an encounter gets a narrow `EncounterContext` with the services it actually
uses. New bosses must not add a member to `Game`, and no boss-specific `Game` partial file may exist.

This is a **move**, not a rewrite: the existing helpers keep their behavior, and public `Game`
methods remain as wrappers for mods.

## Current smell (measured 2026-12-04)

- **24** files matching `Modules/Core/Game/Monster/*Encounter*.cs` contain `using static Game;`.
  The count includes the two registration facades and the out-of-scope hybrid files in that glob
  (Dominus, Malachai, Daresso/Kaom, Piety/Lunaris, Innocence); other hybrids live in differently
  named files. The Stage 6 metric is per migrated in-scope file, not a global zero.
- Many also contain `using static Act6To8Driver;`, `using static Act9To10Encounters;` and
  `using static CampaignBossHelpers;` — four static facades in one file. Those three are stateless
  helper groups: fold them into `BossCombat`/`EncounterMath` when a migrated family uses them, or
  keep them as module-static helpers with **no per-fight state**. Do not add state to them.
- `Game` is a large `partial` class spread across `Combat/`, `StatsSystem.cs`, connection/area
  partials and more. Encounter code can reach all of it.

Useful inventory commands:

```powershell
Get-ChildItem Modules/Core/Game/Monster -Filter *Encounter*.cs |
  Select-String -Pattern 'using static (Game|Act6To8Driver|Act9To10Encounters|CampaignBossHelpers);' |
  Group-Object Filename | Select-Object Count, Name

Get-ChildItem Modules,src -Recurse -Filter *.cs |
  Select-String -Pattern 'partial class Game' |
  ForEach-Object { $_.Path } | Sort-Object -Unique
```

## Target services

Start with three service groups; add a fourth only when a real consumer needs it.

### `EncounterOutput`

Presentation and per-viewer sends:

- `SendWorldRecord`, `ShowBossLifeBar`, `EnsureBossBar`;
- `SpawnTimedEffect`, `ClearAllEffects`, `ExpireEffects`;
- `SendMonsterAction`, `SendWorldRemoval`, `AreaDelay`;
- `ActivePlayers`, `MonsterShown`, `MonsterAsleep`.

### `BossCombat`

Shared combat primitives:

- `CastAction`, `MoveToward`, `StepChaseOrMelee`, `HitBeamLine`;
- `SpawnAdd`, `RetireMonsters`, `HealBoss`;
- `ResolveHits`, `SpawnTimedEffect` (when used as combat);
- `SetInvulnerable`, `SetWorldHidden`, `SetEncounterProximityShield`.

### `EncounterMath`

Pure helpers:

- `PhysicalAttack`, `ElementalSpellAttack`, `HybridAttack`;
- `Distance`, `RingSpot`, `WalkableNear`, `AreaRng`;
- `Monsters.BaseDamage`, `BossKits.AttackFor` wrappers only where needed.

### Optional `EncounterGates`

Only if several families keep the same per-player gate code: `SyncGatesForPlayer`,
`ReleaseGatesForPlayer`, `CreateGate`, `SetGateLocked`. Keep it out of the context until the second
consumer; the first consumer can call the existing helper directly.

## Rules

- The context **delegates** to existing `Game` helpers in the first commit. No behavior moves yet.
- Move an implementation only after one family has passed solo/co-op on the delegating version.
- Public `Game` methods stay callable; the context calls them or the moved service keeps a wrapper.
- No boss-specific members in `Game`. A helper named after one boss belongs in that encounter.
- No new static facade: `BossCombat` and `EncounterOutput` are instance services or module-static
  helpers with no per-fight state.
- `MonsterKit`/`MonsterKitHooks` stay the mob path; do not route mobs through `EncounterContext`.

## Migration steps

1. Add `EncounterContext` with `Output`, `Combat`, `Math` (and `Rng`) delegating to today's helpers.
2. Migrate **one** family (Act 6) to `ctx.Output`/`ctx.Combat`/`ctx.Math`; keep `using static Game`
   out of that family only.
3. Run focused tests + live solo/co-op on that family. Packet order must be identical.
4. Move the implementations of the helpers that family uses into the service classes; keep `Game`
   wrappers.
5. Repeat family by family; a helper moves only when its second consumer appears.
6. After all in-scope families: `using static Game` count in the migrated `*Encounter.cs` files is 0;
   the out-of-scope hybrid bosses keep their current path and are listed in
   [00-context.md](00-context.md). `Game` contains only facade/adapters.

## What stays in `Game`

- Connection/area lifecycle, `AsPlayer`, `AreaTime`, `ActivePlayers` owner.
- Public methods used by mods.
- Thin wrappers that forward to `EncounterOutput`/`BossCombat` for binary/source compatibility.
- Composition root (`GameModule.Load`) and module registration.

## What does not belong in `Game`

- A boss's `Fight`, phases, gates, spawn tables or packet order.
- `using static Game` in encounter code.
- A new partial file named after an encounter.
- Per-fight state in a static field.

## Tests and evidence

- Focused: `AreaEncounterHostTests`, `MonsterControllerTests`, `CampaignActs6To10ParityTests`,
  `BossKitsTests`.
- Full Data/Core/Gateway/AI matrix in Stage 7.
- `mod-compat`: 9 published mods, 0 missing references.
- Live: one migrated family solo + co-op; same cast packets, bars, markers; hot reload.
- Metric: `using static Game` in the migrated `*Encounter.cs` files goes to 0; the two registration
  facades and the out-of-scope hybrid files in that glob are the recorded exception. `partial class
  Game` has no encounter-named file.

## Commits

1. `refactor(game): add the encounter context services`
   - wrappers only; no family migration.
2. `refactor(act6): use the encounter context`
   - one family, no behavior change.
3. `refactor(game): move shared encounter helpers out of the facade`
   - move only helpers with a moved consumer.
4. Repeat per family in [06d](06d-migration-batches.md).

Do not combine a helper move with a family behavior change.

## Risks

| Risk | Mitigation |
|---|---|
| Public `Game` API breaks a mod | Keep wrappers; run `mod-compat` after each move |
| Packet order changes | Move one family at a time; compare log hex |
| Context becomes a second god object | Three service groups; add only on a real consumer |
| Helper move changes behavior | Delegate first, move implementation after live evidence |
| Static helper state | Services carry no per-fight state; fights own their state |
| Mods call a moved helper directly | Keep the `Game` wrapper; mark obsolete only if a replacement exists |

## Acceptance

- No `using static Game` in a migrated `*Encounter.cs`.
- No encounter-named `Game` partial file.
- `Game` diff for a new boss is zero.
- Focused tests and `mod-compat` green.
- One family live solo/co-op with identical packet hex.

## Implementation record (delivered, Act 6 pilot)

Commit `ff759f02b`.

- `EncounterContext` now carries `Output` (`EncounterOutput`: `SendWorldRecord`, `AreaDelay`) and
  `Formulas` (`EncounterMath`: `InGracePeriod`, `ActionFactor`), plus the existing `Rng`. The name
  `Formulas` (not `Math`) is deliberate: a fight property called `Math` would shadow `System.Math`.
  The services delegate to today's `Game` helpers; only what the pilot consumes is wrapped.
- Act 6 (Ryslatha/Abberath/Tukohama/Shavronne) has no `using static Game`. Its fight code uses the
  context services or the context `Rng`; the remaining framework statics are qualified
  (`Game.CurrentGameWork`, `Game.Monsters`, `Game.SpawnMonster`, `Game.Scenes`). The stateless helper
  usings (`Act6To8Driver`, `CampaignBossHelpers`, `Program`) stay, as this plan allows.
- The per-fight `Fight` gets the encounter (Ryslatha/Abberath already held it; Tukohama/Shavronne now
  take it in the constructor) and exposes `Output`/`Formulas`/`Rng` to keep the call sites readable.

Evidence: solution build Debug 0 warnings/0 errors; focused 19/19; full Gateway **1471 passed, 1
skipped, 0 failed** (1472); Data 47/47, Core 568/568. Live Ryslatha after the split: one
`Ryslatha controller active for 0x8000020`, then `[Ryslatha] Parasite Spit` and `[Ryslatha] Spawn
Eggs` on cadence.

## Read next

- [06a-contract-and-registry.md](06a-contract-and-registry.md) — the host and instance store.
- [06c-mob-authoring.md](06c-mob-authoring.md) — why mobs do not use this context.
