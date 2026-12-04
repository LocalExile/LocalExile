# 06d - Migration batches

Concrete plan for [06-encounter-contract.md](06-encounter-contract.md). Status: delivered.

> **Read first:** [PLAN.md](PLAN.md), [SESSION.md](SESSION.md), [06-encounter-contract.md](06-encounter-contract.md),
> [06a](06a-contract-and-registry.md), [06b](06b-game-facade-split.md), [06c](06c-mob-authoring.md),
> and [RESEARCH.md](RESEARCH.md#mmo-server-and-mob-ai). Do not migrate a family without the adapter
> and the host tests from 06a.

## Goal

Move the authored encounters from static classes to `IEncounter` instances one family at a time,
with no behavior change and a one-commit rollback per family.

This is the Strangler Fig contract phase: the adapter from [06a](06a-contract-and-registry.md) keeps
every old row callable; each family then moves behind the same host seam.

## Order

| Batch | Family | Classes/areas | Why this order |
|---|---|---|---|
| 1 | Act 6 | Ryslatha, Abberath, Tukohama, Shavronne | smallest; all four already host-owned and live-tested in Stage 4 |
| 2 | Act 7 | Maligaro, Ralakesh, Gruthkul | Gruthkul is the Stage 1 pilot; Maligaro/Ralakesh are zero-`Bind` |
| 3 | Act 8 | Tolman, Gemling, Dawn/Dusk, side bosses | kill/entry/use hooks already host-deferred |
| 4 | Act 9 | Shakari, Garukhan, Rotting Core, General Adus | `Bind` gates and the mummy event |
| 5 | Act 10 | Plaguewing, Avarius, Vilenta | Vilenta `Bind` gates; the rest zero-`Bind` |
| 6 | Atlas | `AtlasBosses` + 15 subclasses | Stage 3 already host-owned; wrap last to avoid touching all subclasses early |
| 7 | King | `KingInMists` | Stage 5 `FightHost`; migrate only if it is an area encounter |

If Stage 5 already moved King to `IEncounter`, King is done; if it uses `FightHost`, record the
exception and do not force it into the area table.

Atlas note: while `AtlasBosses.Tick` is still called after the binding rows in `StepEncounters`,
the Atlas family must not also be registered as an `IEncounter`. When Atlas moves, remove the
trailing `AtlasBosses.Tick` call in the same commit, or the fight steps twice.

## Per-family recipe

1. **Adapter check.** The family is already wrapped by `StaticEncounterAdapter` from 06a. Run
   focused tests; behavior must be identical.
2. **Instance object.**
   - Convert `public static class XEncounter` to `sealed class XEncounter : IEncounter` (or
     `BossEncounter` if the thin base helps).
   - Move `Fight` from a static `RuleTable<InstanceState, Fight>` to a field on the instance.
   - Constructor takes `EncounterContext`; no `using static Game`.
   - Keep `Step`/`Bind` bodies as they are; only the receiver and state location change.
3. **Registration.**
   - `host.Register(area, name, ctx => new XEncounter(ctx));`
   - Remove the old delegate row in the **same commit**; never leave two owners.
4. **Lifecycle.**
   - `Leaving` moves to `IEncounter.Leaving`; remove the old `PlayerLeaving` row only when the host
     routes it.
   - `CleanupOnUnload` becomes `Stop`; keep the old hook until the host calls `Stop`.
5. **Context services.**
   - Replace `using static Game` with `ctx.Output`/`ctx.Combat`/`ctx.Math` per
     [06b](06b-game-facade-split.md). If a helper is not in the context yet, add the wrapper first;
     do not change behavior.
6. **Live evidence.**
   - Solo: one controller/step, existing cast cadence, kill/cleanup.
   - Co-op: second viewer `Bind`, one cast packet on both connections.
   - Hot reload: `Stop` old instance, new registration, no stale task, no duplicate step.
   - Leave/re-enter: `Leaving` clears per-player state; saved phases still restore.
7. **Record.** Area, class, boss, solo/co-op, log excerpts, commit range in the stage doc.

Do not combine two families in one commit. Do not combine a family move with a helper
implementation move; wrappers first, implementation after evidence.

### Illustrative shape (not final code)

```csharp
// before: static class, static store, delegates
public static class RalakeshEncounter
{
    static readonly RuleTable<InstanceState, Fight> Fights = new();
    public static async Task HostStep(Player player) { /* FightFor + Step */ }
}

// after: one object per instance, host owns it
sealed class RalakeshEncounter(EncounterContext context) : IEncounter
{
    readonly Fight fight = new(context);

    public Task Bind(Player viewer) => Task.CompletedTask;
    public Task Step(Player runner, double now) => fight.Step(runner, now);
    public Task Leaving(Player player) => Task.CompletedTask;
    public void Stop() => fight.StopAndClear();
}
```

The `Fight` keeps its authored `Step` body; only its state location and the call receiver change.
`Bind` is `null` behavior for Ralakesh, `SyncGatesForPlayer` for Garukhan, and so on.

## Tests per family

- Focused: `AreaEncounterHostTests`, `MonsterControllerTests`, `CampaignActs6To10ParityTests`,
  `BossKitsTests`.
- The family's own encounter tests, if any.
- Full Gateway suite only at the batch boundary, not per class (unless a shared seam changed).
- `mod-compat` after a `Game` helper move.

## Acceptance per family

- One `Step` per area frame; no duplicate `controller active`/`fight started` log.
- `Bind` runs for every viewer before `Step`.
- `Leaving` clears the same per-player buffs/gates.
- `Stop` clears the same fight state as `CleanupOnUnload`.
- No static `RuleTable`/`Gate` left in the family.
- No `using static Game` left in the family.
- Co-op cast packet hex identical on both connections.
- Rollback is one revert; the adapter still serves the old rows.

## Commit names

```
refactor(act6): make the encounters instance objects
refactor(act7): make the encounters instance objects
refactor(act8): make the encounters instance objects
refactor(act9): make the encounters instance objects
refactor(act10): make the encounters instance objects
refactor(atlas): make the Atlas fights instance objects
refactor(king): make the King encounter instance-owned
```

Each commit is one family (or one tightly coupled pair, as in Stage 4). The commit body names the
deleted static store and the live evidence.

## Evidence table

Fill this in as each family lands. `pending` is the only allowed placeholder; do not mark a row
`verified` without the log excerpt.

| Family | Classes/areas | Commit | Live evidence (solo / co-op / reload) | Status |
|---|---|---|---|---|
| Act 6 | Ryslatha `2_6_11`; Abberath `2_6_8`; Tukohama `2_6_5`; Shavronne/Brutus `2_6_7_2` | `3e9a834c5` + `ff759f02b` | solo: Ryslatha `controller active` + `Parasite Spit`; Abberath jump-out markers + `Meteor Upheaval`; Tukohama `Sunder`; Shavronne `Lightning Pulse`/`Summon Tome`/`Barrage`; Ryslatha smoke after the context split (`Parasite Spit`, `Spawn Eggs`). reload: Game unloaded/loaded mid-Ryslatha (19:19:58/19:20:01), one action cadence after. leave/re-enter: no duplicate controller. Co-op: `pending` (private-arena `/goto` limit). | verified |
| Act 7 | Maligaro `2_7_5_map`; Ralakesh `2_7_7`; Gruthkul `2_7_9` | `8c38a9a1f` | solo: Gruthkul `controller active` + `[Gruthkul] Upheaval`/`Despair Wave 1`; Maligaro `Sanctum controller active` + `[Maligaro] Teleport Slam`; Ralakesh/Greust `controller active` + `[Greust] Spear Barrage`. No static fight store, no `using static Game`; Gruthkul's old `Tick` removed with the host move. Co-op: `pending`. | verified |
| Act 8 | Tolman `2_8_8`; Gemling `2_8_9`; Dawn `2_8_12_2`; Dusk `2_8_7_2`; side bosses `2_6_9`, `2_6_13`, `2_8_2_1`, `2_8_5`, `2_8_6`, `2_8_11` | `04eecfe95` | solo: Gemling `Fireball/Glacial Cascade/Earthquake T1`, `/kill all` -> `3 fallen -> 4 survivors healed ... Tier 2`; Dawn `Bladefall`/`Ion Cannon`/`Thrown Shield`; Dusk `Barrage`/`Curved Glaives`/`Cold Flame Dash`; Tolman event + Waves 1-3; Toxic Conduits 5 Aberrations -> `Towering Aberration`. No static fight store, no `using static Game`; kill hooks route to the live encounter via the host. Co-op: `pending`. | verified |
| Act 9 | Shakari `2_9_4`; Garukhan/Kira `2_9_8`; Rotting Core `2_9_10_2`; General Adus/Basilisk/Mummy `2_9_9`, `2_9_6`, `2_9_3` | `857c85b9e` | solo: Shakari P1 `Melee`/`ShakariTailStrike`; Garukhan `Melee`/`GarukhanTornadoCascade`/`GarukhanChargedDashMedium` with the `Bind` gate sync; DoedreSoul `WandStrikeTrio`/`StonePillarVulnerability`/`SummonZombies`/`DoedreScreech`; General Adus `Melee`/`QuakeSlam`/`LivingBomb`. Mummy chest is created by the host (`EnsureMummyChest`); its `Use` wave run was not repeated because the kept instance had `open=2`. No static fight store, no `using static Game`; kill/use hooks route to the live encounter. Co-op: `pending`. | verified (mummy `Use` pending) |
| Act 10 | Plaguewing/Bannon `2_10_1`; Avarius `2_10_4`; Vilenta `2_10_7` | `a13eea7ca` | solo: Vilenta `VilentaDash`/`VilentaGeometryAttackRight`/Melee with the door `Bind`; Avarius `AvariusWickermanRapidProjectile`/`AvariusCleaveWickerman`/Melee; Bannon defense Wave 1 -> `/kill all` -> Plaguewing -> `a10q1-RescuedBannon` and the cleanup line. No static fight store, no `using static Game`; the Plaguewing kill hook only grants the flag. Co-op: `pending`. | verified |
| Atlas | `AtlasBosses` + 15 subclasses | `c3cb6f536` + `af90a3c92` | live: `0x8000001 The Shaper ... fight started, its steps run here`, then `uses area skill 0x4003` and an area hit; a second spawned Shaper starts its own fight. The family registers under `EncounterRegistration.AllAreas` (runs after every area's exact rows); the trailing `AtlasBosses.Tick` call and the `Store` fight table are gone. Co-op: `pending`. | verified |
| King | `KingInMists` (`FightHost`, or `IEncounter` if it fits) | `pending` | `pending` | pending |

Template for a filled row:

```
<hash> — solo: <boss, one controller/step, cast cadence, kill/cleanup>; co-op: <viewer Bind,
same packet hex on both connections>; reload: <Stop, new registration, no stale task/duplicate
step>; logs: <path:line excerpt>.
```

## Rollback

- Revert the family commit; the adapter row from 06a is restored.
- Do not revert 06a while a family still depends on the contract.
- A failed family stays on the adapter; later families can still move.

## Exit

- All in-scope families are `IEncounter` instances; the adapter is unused and deleted.
- No `using static Game` in a migrated `*Encounter.cs`; the two registration facades and the
  out-of-scope hybrid bosses are the recorded exception.
- No static encounter store/gate.
- Stage 7 matrix green.

## Delivered record

All seven families are on the host: Acts 6-10 (`3e9a834c5`/`ff759f02b`, `8c38a9a1f`, `04eecfe95`,
`857c85b9e`, `a13eea7ca`), Atlas (`c3cb6f536`), King on its `FightHost` (Stage 5 exception). The
transitional `StaticEncounterAdapter`/`BindEncounter` path is deleted (`af90a3c92`), and the host's
`EncounterRegistration.AllAreas` wildcard runs the Atlas family after each area's exact rows. The
evidence table above records the solo/reload/leave checks; co-op for the private-arena families is
still open, and Stage 7 runs the full matrix.

## Read next

- [07-final-validation.md](07-final-validation.md) - the gate after all in-scope families.
- [06c-mob-authoring.md](06c-mob-authoring.md) — why mobs are not in this migration.
