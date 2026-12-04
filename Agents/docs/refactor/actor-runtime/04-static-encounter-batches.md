# 04 - Static encounter batches (Act 6-10)

Status: planned. Depends on [01](01-area-controller-host.md). Parent: [PLAN.md](PLAN.md).

## Goal

Move the static `*Encounter` fights from per-player `GameEvents.AreaTick` to the area host, in small
family batches, with **one simulation owner per fight**.

The important part is not the registration swap. It is the split that the per-player tick hid:

- **Bind** per viewer: boss bar, scene markers, per-player objects and effects.
- **Step** once per area: phases, adds, hazards, damage and packets.

Without that split, moving to a single runner would silently break co-op: the runner would see the
markers and the second player would not.

## Scope

In scope: the encounters registered by `Act6To8Encounters.Register` and
`Act9To10Encounters.Register`, plus `Act6To8SideBossPolish`.

Out of scope (hybrid bosses, see [00-context.md](00-context.md)): Dominus, Malachai, Izaro,
Piety/Lunaris, Innocence, Daresso/Kaom, Solaris/Lunaris, Yugul, Kitava, EarlyAct and Settlers
bosses. They keep their current path until a follow-up audit.

Gruthkul is already migrated in [01](01-area-controller-host.md); this stage moves it into the host's
binding table and uses it as the table's first proof.

## Current pattern

`Act6To8Encounters.cs:78-139` and `Act9To10Encounters.cs:51-104` register, per encounter:

- `GameEvents.AreaTick.Add(owner, GameEvents.InArea(area, Tick))` - per player;
- `PlayerLeaving` - per player;
- `CleanupOnUnload` - per module lifetime;
- for some: `MonsterKilled` / `Kill` hooks.

Each `Tick(Player)` normally:

1. checks the layout/connection state;
2. finds or creates a per-instance `Fight`;
3. takes the fight `Gate`;
4. calls `Step` only for `IsMonsterRunner(player)`.

The per-player call is also what gives every player the per-player setup inside `Step`
(`EnsureBossBar`, `BindSceneMarkers`, per-player effects). Removing it without a bind split is the
main hazard of this stage.

## Host binding table

Add to `AreaEncounterHost.cs`:

```
readonly record struct EncounterBinding(string Area, string Name, Func<Player, Task> Bind, Func<Player, Task> Step);
static readonly Dictionary<string, List<EncounterBinding>> Bindings = new(StringComparer.Ordinal);

internal static void BindEncounter(EncounterBinding binding) { ... }   // idempotent by (Area, Name)
```

The pass:

```
foreach (var binding in BindingsFor(runner.Layout.Id))
{
    foreach (var viewer in ActivePlayers(runner))
        await binding.Bind(viewer);
    await binding.Step(runner);
}
```

- The table is static Game-module state; it resets with the module on reload.
- `BindEncounter` replaces an entry with the same `(Area, Name)`, so a repeated `Register` is safe.
- Gruthkul becomes the first row: `Bind` is a no-op (its bar is ensured per active player), `Step` is
  `GruthkulEncounter.HostStep`.
- The table is small (one or two entries per area); a dictionary lookup is cheaper than the old
  per-player callback list.

## Per-encounter split

For each class, split the existing `Tick` into:

```
static Task Bind(Player viewer)   // idempotent per viewer
static Task Step(Player runner)   // one step per area
```

Guidelines:

- `Bind` runs for every viewer before `Step`. It must be safe to call every frame; use the
  existing `BossBars`/`Scenes`/`Bound*` sets to make it cheap.
- Anything in the current `Step` that sends to a specific player only on first initialisation
  belongs in `Bind`: scene markers, quest objects, boss bar, per-player effect records.
- Anything that changes the fight simulation, adds, phases, hazards or damage stays in `Step`.
- A model/timeline registration is **per fight**, not per viewer. `Bind(viewer)` must not reset
  the timeline's start time or the phase index; register once on the first fight step and keep the
  registration idempotent.
- If a class currently calls `BindSceneMarkers(runner, ...)` inside `Step`, move that call to
  `Bind(viewer)` or make it iterate `ActivePlayers`. Do not leave it runner-only.
- Keep the `Fight` store keyed by `InstanceState`; do not re-key in this stage.
- Remove the per-fight `Gate` after the batch's solo/co-op check passes. The host pass is the only
  caller. Until then, leave the gate in place.
- Keep `Leaving` and `CleanupOnUnload` exactly where they are. `Leaving` remains the per-player
  cleanup hook.
- Do not add a second lifecycle path. `IMonsterController.OnDamaged`/`OnAddDied`/`OnPlayerLeft`
  have no callers today; wire one only when a migrated class actually consumes it. Otherwise the
  stage 5 cleanup deletes the dead members.

## Batches

Each batch is one mergeable slice with one commit per encounter (or per tightly coupled pair) and a
validation commit. A batch is not done until solo **and** co-op pass.

### Batch A - Act 6

| Class | Area | Notes |
|---|---|---|
| `RyslathaEncounter` | `2_6_11` | nest/eggs, single boss; start here |
| `AbberathEncounter` | `2_6_8` | phase 1 -> phase 2 form swap |
| `TukohamaEncounter` | `2_6_5` | boss + three totem types |
| `ShavronneBrutusEncounter` | `2_6_7_2` | two bosses, shared phase |

### Batch B - Act 7

| Class | Area | Notes |
|---|---|---|
| `MaligaroSanctumEncounter` | `2_7_5_map` | Maligaro + Black Death + Fidelitas |
| `RalakeshEncounter` | `2_7_7` | four avatars, shared phase |

Gruthkul (`2_7_9`) is the table's first row from stage 1.

### Batch C - Act 8

| Class | Area | Notes |
|---|---|---|
| `TolmanEncounter` | `2_8_8` | single boss |
| `GemlingLegionEncounter` | `2_8_9` | four bosses + kill hooks |
| `DawnDuskEncounters` | `2_8_12_2`, `2_8_7_2` | pair, two areas, one binding per area |
| `Act6To8SideBossPolish` | 5 areas | one binding per area; kill hooks |

### Batch D - Act 9

| Class | Area | Notes |
|---|---|---|
| `ShakariEncounter` | `2_9_4` | two forms + scorpion adds |
| `GarukhanKiraEncounter` | `2_9_8` | pair + kill hook |
| `RottingCoreSoulsEncounter` | `2_9_10_2` | three souls + adds |
| `GeneralAdusBasiliskEncounters` | `2_9_9`, `2_9_6`, `2_9_3` | three areas, entry/use events |

### Batch E - Act 10

| Class | Area | Notes |
|---|---|---|
| `PlaguewingBannonEncounter` | `2_10_1` | defense event + kill hook |
| `AvariusReassembledEncounter` | `2_10_4` | boss + guardians |
| `VilentaEncounter` | `2_10_7` | boss + test subjects |

## Work plan and commits

1. **`refactor(actor-runtime): add the encounter binding table`**
   - Add `EncounterBinding` and `BindEncounter`.
   - Move Gruthkul from the hard-coded `if` into the table.
   - No behavior change; verify Gruthkul solo.
2. **Batch A** - one commit per class, then `refactor(act6): remove the migrated AreaTick rows and
   gates`. Validate solo + co-op.
3. **Batch B** - same pattern.
4. **Batch C** - same pattern; the side-polish commit covers all five areas.
5. **Batch D** - same pattern.
6. **Batch E** - same pattern.
7. **`chore(actor-runtime): audit the static encounter lifecycle`**
   - List every remaining `AreaTick` in the two registries; none for migrated classes.
   - Decide each unused `IMonsterController` hook: wire with a real consumer or delete in stage 5.
8. **`docs(actor-runtime): record the static encounter evidence`**

Do not batch two families into one commit. A family that fails live can be reverted without
touching the others.

## Parity contract per class

- `Tick`/`Step` early-return conditions and the per-instance fight key.
- Phase thresholds, form swaps, add waves, hazards, forced states and immunities.
- `Leaving` clears the same per-player buffs/exposures.
- `CleanupOnUnload` stops the same fights and clears the same state.
- `EnsureBossBar` and scene markers reach every active viewer, including a late joiner.
- `MonsterSwing` / `MonsterAreaContact` and per-player packet order.
- Exactly one `Step` per area frame; no duplicate add spawn, wave or damage tick.

## Tests and evidence

Automated:

- `MonsterControllerTests` stays green (the Act 6-8/9-10 predicates must still answer exactly as
  before).
- `CampaignActs6To10ParityTests` stays green (catalog/drop parity; it does not step fights).
- AI suite and Gateway suite.
- One host-table test after step 1: two `BindEncounter` calls with the same `(Area, Name)` replace,
  not duplicate, and a matching area returns exactly one binding. Reuse this for the whole stage.

Live, per class:

- Solo: enter the area, trigger the fight, play one full phase and the kill.
- Co-op: second player enters before and after the first phase; check bar, markers, effects,
  damage and adds on both clients.
- `Leaving`: leave mid-fight; per-player buffs/exposures clear; the fight continues or idles as
  before.
- Hot reload: unload/load Game; the binding table is rebuilt once; the fight resets cleanly.
- Logs: no duplicate `fight started`, no duplicate wave/phase log, no error line.

Record the area, class, boss, solo/co-op, log excerpts and commit range per class.

## Research notes

- [Branch by Abstraction](https://martinfowler.com/bliki/BranchByAbstraction.html) and
  [Legacy Seam](https://martinfowler.com/bliki/LegacySeam.html) - move each family behind the same
  host seam, then delete its old `AreaTick` row.
- [Characterization Testing](https://michaelfeathers.silvrback.com/characterization-testing) - capture
  the current `Fight.Step` behavior before splitting `Bind` and `Step`.
- [State](https://gameprogrammingpatterns.com/state.html) - per-player markers are not phase state;
  keep first-initialization sends in `Bind`, keep simulation in `Step`.
- [Update Method](https://gameprogrammingpatterns.com/update-method.html) - one `Step` per fight per
  area frame; the update order remains part of the packet contract.

The annotated versions and limits are in [RESEARCH.md](RESEARCH.md#migration-mechanics).

## Rollback

- Each encounter is one commit. Revert it to restore its `AreaTick` row and `Gate`.
- The binding table and Gruthkul row are independent of the batches.
- No data or save migration.

## Risks and mitigations

| Risk | Mitigation |
|---|---|
| A late joiner misses markers/bar | Bind every `ActivePlayers` viewer before `Step`; co-op check per batch |
| `Step` still contains per-player setup | Audit each `Tick` before splitting; move first-init sends to `Bind` |
| A class uses `runner` for all sends | `Tick` already uses `ActivePlayers`/`EnsureBossBar` in most classes; audit the rest |
| Removing `Gate` early exposes a second caller | Remove only after the batch's solo/co-op check; grep for direct `Tick` calls |
| Hot reload duplicates bindings | `BindEncounter` replaces by `(Area, Name)`; table is module-static |
| 16 classes at once | One class per commit, one family per batch, live per class |
| Unused hooks become dead code | Audit in step 7; wire with a consumer or delete in stage 5 |

## Exit checklist

- [ ] No production `AreaTick` row for any migrated class.
- [ ] Every migrated class has a `Bind(viewer)` and a `Step(runner)`; no per-player setup left in
      `Step`.
- [ ] Per-fight gates removed after each batch's co-op check.
- [ ] Host table replaces rather than duplicates on reload.
- [ ] Each class has solo and co-op evidence.
- [ ] Remaining `AreaTick` rows are only the out-of-scope hybrid bosses.
- [ ] Lifecycle hook audit recorded.
- [ ] [PLAN.md](PLAN.md) stage status updated.

## References

- [PLAN.md](PLAN.md), [00-context.md](00-context.md), [01](01-area-controller-host.md),
  [03](03-atlas-boss-host.md)
- [05-king-in-the-mists.md](05-king-in-the-mists.md)
- `Modules/Core/Game/Monster/Act6To8Encounters.cs`
- `Modules/Core/Game/Monster/Act9To10Encounters.cs`
- `Modules/Core/Game/Monster/Act6To8SideBossPolish.cs`
- `Modules/Core/Game/Monster/*Encounter.cs`
- `Modules/Core/Game/GameModule.cs:314-389`
- [dev/live-testing.md](../../dev/live-testing.md)
