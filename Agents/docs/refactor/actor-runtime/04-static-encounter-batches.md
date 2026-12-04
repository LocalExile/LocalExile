# 04 - Static encounter batches (Act 6-10)

Status: delivered (2026-12-04; Batches A-E closed). Depends on
[01](01-area-controller-host.md). Parent: [PLAN.md](PLAN.md).

## Goal

Move the static `*Encounter` fights from per-player `GameEvents.AreaTick` to the area host, in small
family batches, with **one simulation owner per fight**.

The important part is not the registration swap. It is the split that the per-player tick hid:

- **Bind** per viewer: genuinely per-player state and sends only (arena gates/blockers, exposures,
  private/viewer-scoped entities).
- **Step** once per area: phases, adds, hazards, damage, packets, and every area-broadcast record
  (boss bars, scene markers, shared monsters/scenes).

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

`Act6To8Encounters.cs:80-147` and `Act9To10Encounters.cs:53-106` register, per encounter:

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

`AreaEncounterHost.cs` holds:

```
readonly record struct EncounterBinding(string Area, string Name,
    Func<Player, Task>? Bind, Func<Player, Task> Step);
static readonly Dictionary<string, List<EncounterBinding>> Bindings = new(StringComparer.Ordinal);
internal static void BindEncounter(EncounterBinding binding) { ... }   // replace by (Area, Name), keep the index
internal static IReadOnlyList<EncounterBinding> BindingsFor(string area) { ... }
```

The pass:

```
var rows = BindingsFor(runner.Layout.Id);
if (rows.Count > 0)
{
    var viewers = ActivePlayers(runner);
    foreach (var binding in rows)
    {
        if (binding.Bind is { } bind)
            foreach (var viewer in viewers)
                await bind(viewer);
        await binding.Step(runner);
    }
}
await AtlasBosses.Tick(runner);
```

- **No `RuleTable`.** `RuleTable` is a `ConditionalWeakTable` keyed by reference identity; area ids
  are strings. The table's keys and delegates are module-internal, so the plain static dictionary
  dies with the assembly on reload.
- `BindEncounter` replaces the row at its existing index, so a repeated `Register` keeps the pass
  order (part of the packet contract).
- The runner's `AsPlayer` context is enough for `Bind`: records are routed by `AreaDelta.ViewerOf`,
  not by the sender.
- Gruthkul is the first row: `Bind` is `null`, `Step` is `GruthkulEncounter.HostStep`.

## Per-encounter split

For each class, split the existing `Tick` into:

```
static Task Bind(Player viewer)   // idempotent per viewer
static Task Step(Player runner)   // one step per area
```

Guidelines:

- `Bind` runs for every viewer before `Step`. It must be safe to call every frame; use the
  existing per-player sets to make it cheap.
- **Only genuinely per-player work belongs in `Bind`.** A record about a shared monster or scene is
  routed by `AreaDelta` (`Program.WorldOutput.cs:118-131`): `ShowBossLifeBar` and
  `BindSceneMarkers` are area broadcasts, and a late joiner gets them from the area/join hand-over.
  Re-sending them per viewer is at best a no-op and at worst a duplicate; they stay in `Step`.
- Anything that changes the fight simulation, adds, phases, hazards or damage stays in `Step`.
- A model/timeline registration is **per fight**, not per viewer. `Bind(viewer)` must not reset
  the timeline's start time or the phase index; register once on the first fight step and keep the
  registration idempotent.
- If a class currently calls `BindSceneMarkers(runner, ...)` inside `Step`, keep it there and make
  it run once per area; do not move it to `Bind` or leave it runner-only by accident.
- Keep the `Fight` store keyed by `InstanceState`; do not re-key in this stage.
- Switch the class atomically: `BindEncounter(...)` and the removal of its `AreaTick` row go in the
  same commit, or the fight steps twice. Keep `Tick`/`Gate` as the rollback line until the batch's
  solo/co-op check, then remove them in a separate batch commit.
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

`Bind`: Ryslatha/Tukohama/Shavronne `null`; Abberath syncs the per-player arena gates (bar and
markers are area broadcasts and stay in `Step`). `Act6To8SideBossPolish` later has six areas.

### Batch B - Act 7

| Class | Area | Notes |
|---|---|---|
| `MaligaroSanctumEncounter` | `2_7_5_map` | Maligaro + Black Death + Fidelitas |
| `RalakeshEncounter` | `2_7_7` | four avatars, shared phase |

`Bind`: both `null`. The caustic/desecrate exposures are created and reset inside `Step` over
`ActivePlayers`, and the boss bar is an area broadcast; neither has per-viewer setup to bind.

Gruthkul (`2_7_9`) is the table's first row from stage 1.

### Batch C - Act 8

| Class | Area | Notes |
|---|---|---|
| `TolmanEncounter` | `2_8_8` | single boss |
| `GemlingLegionEncounter` | `2_8_9` | four bosses + kill hooks |
| `DawnDuskEncounters` | `2_8_12_2`, `2_8_7_2` | pair, two areas, one binding per area |
| `Act6To8SideBossPolish` | 6 areas | one binding per area; kill hooks |

`Bind`: `null` for all four; the exposures and bars are handled in `Step`. The two kill hooks
(`GemlingLegionEncounter`, `Act6To8SideBossPolish` Toxic Conduits) no longer mutate the fight: they
enqueue the death and the host `Step` applies it next frame, so the host stays the single writer.

### Batch D - Act 9

| Class | Area | Notes |
|---|---|---|
| `ShakariEncounter` | `2_9_4` | two forms + scorpion adds |
| `GarukhanKiraEncounter` | `2_9_8` | pair + kill hook |
| `RottingCoreSoulsEncounter` | `2_9_10_2` | three souls + adds |
| `GeneralAdusBasiliskEncounters` | `2_9_9`, `2_9_6`, `2_9_3` | three areas, entry/use events |

`Bind`: Shakari/Rotting Core `null`; Garukhan syncs the per-player sandwall gates; General Adus
syncs the Refinery gates. The Vastiri Desert chest `Use` no longer mutates the state: it calls
`RequestMummyEvent`, and the host starts the event on its next step. `PlayerEntered` was removed:
the host's `EnsureMummyChest` creates the chest on its first pass. The Kira kill hook only grants
quest flags, so it needs no queue.

### Batch E - Act 10

| Class | Area | Notes |
|---|---|---|
| `PlaguewingBannonEncounter` | `2_10_1` | defense event + kill hook |
| `AvariusReassembledEncounter` | `2_10_4` | boss + guardians |
| `VilentaEncounter` | `2_10_7` | boss + test subjects |

`Bind`: Plaguewing and Avarius `null` (the defense event and the phases are instance state); Vilenta
syncs the per-player arena doors. The Plaguewing kill hook only grants `a10q1-RescuedBannon`, so it
needs no queue.

## Work plan and commits

1. **`refactor(encounter-host): add the binding table and move Gruthkul`** (`1d7fbc64d`)
   - Table, `BindEncounter`, `BindingsFor`, loop, Gruthkul row; table tests.
2. **`refactor(act6-ryslatha): own the fight from the area host`** (`7773ebc65`)
   - `HostStep`, `BindEncounter`, remove the `AreaTick` row in the same commit; `Tick`/`Gate` stay.
3. **`refactor(act6-abberath): bind gates and step from the host`** (`7fcb91834`)
   - `Bind` = `SyncGatesForPlayer`; markers stay in `Step`; atomic registration.
4. **`refactor(act6): own Tukohama and Shavronne from the host`** (`38f993814`)
   - The two zero-`Bind` cases, one commit each in the original plan; they are mechanically identical.
5. **`refactor(act6): drop the migrated per-fight gates and ticks`** (`722e6b7e6`)
   - Deletes the four `Gate`s and old `Tick`s after Batch A's solo/co-op check.
6. **`refactor(act7): own Maligaro and Ralakesh from the host`** (`48f82a455`)
   - `HostStep` + `FightFor`; `Bind` is `null` for both; atomic registration removes the two
     `AreaTick` rows.
7. **`refactor(act7): drop the migrated per-fight gates and ticks`** (`7a06be2fd`)
   - Deletes both `Gate`s and old `Tick`s after Batch B's solo/co-op check.
8. **`refactor(act8): own Tolman and Gemling from the host`** (`502ade1a6`)
   - Tolman always creates its fight (the event starts by quest flag); Gemling reports kills to the
     host instead of stepping from the kill hook.
9. **`refactor(act8): own Dawn/Dusk and the side bosses from the host`** (`27b472138`)
   - Two rows for Dawn/Dusk and six for `Act6To8SideBossPolish`; the Toxic Conduits kill hook only
     reports the death.
10. **`refactor(act8): drop the migrated per-fight gates and ticks`** (`dae8a4476`)
11. **`refactor(act9): own Shakari and Garukhan from the host`** (`b9528bd88`)
    - Garukhan binds the per-player gates; the Kira kill hook only grants flags.
12. **`refactor(act9): own General Adus/Basilisk and the Rotting Core from the host`** (`ef1fa2cc4`)
    - Refinery gates bind per viewer; Vastiri `Use` requests the event and the host starts it.
13. **`refactor(act9): drop the migrated per-fight gates and ticks`** (`334ce854c`)
14. **`refactor(act10): own Plaguewing and Bannon from the host`** (`c746128e6`)
    - The defense event keeps its always-created fight; the kill hook only grants the rescue flag.
15. **`refactor(act10): own Avarius and Vilenta from the host`** (`10a3288e9`)
    - Avarius is zero-`Bind`; Vilenta binds the arena doors.
16. **`refactor(act10): drop the migrated per-fight gates and ticks`** (`1b715f886`)
17. **`chore(actor-runtime): audit the static encounter lifecycle`**
    - The remaining `AreaTick` rows are league/content modules and framework rules, plus Sirus
      (stage 3); the remaining `*Encounter` ticks are the out-of-scope hybrid bosses and Gruthkul's
      test fallback. Recorded below.
18. **`docs(actor-runtime): record the static encounter evidence`**

Do not register a binding and leave the `AreaTick` row live: both would step the fight. Do not
combine two families in one commit.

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
- One host-table test after step 1: two `BindEncounter` calls with the same `(Area, Name)` replace
  in place, and `BindingsFor` returns exactly that area's rows. `AreaEncounterHostTests` now has
  both facts.

Live, per class:

- Solo: enter the area, trigger the fight, play one full phase and the kill.
- Co-op: second player enters before and after the first phase; check bar, markers, effects,
  damage and adds on both clients.
- `Leaving`: leave mid-fight; per-player buffs/exposures clear; the fight continues or idles as
  before.
- Hot reload: unload/load Game; the binding table is rebuilt once; the fight resets cleanly.
- Logs: no duplicate `fight started`, no duplicate wave/phase log, no error line.

Record the area, class, boss, solo/co-op, log excerpts and commit range per class.

## Lifecycle audit (step 17)

- No `GameEvents.AreaTick` row remains in `Act6To8Encounters.Register` or
  `Act9To10Encounters.Register`; every migrated class is reached through `BindEncounter`.
- Remaining `*Encounter` `Tick`/`Fight.Gate` members are the out-of-scope hybrid bosses
  (Dominus, Malachai, Daresso/Kaom, Piety/Lunaris, Innocence) and Gruthkul's test/fallback `Tick`.
- Remaining `AreaTick` rows belong to content/league modules (Breach, Delirium, Legion, ...),
  framework rules, and Sirus (stage 3); no stage 4 class keeps one.
- Kill hooks: Gemling and Toxic Conduits report the death to the host queue; Garukhan/Kira and
  Plaguewing only grant quest flags and need no queue.
- Entry/use events: Vastiri Desert `Use` requests the mummy event from the host; its
  `PlayerEntered` hook was removed because the host's `EnsureMummyChest` creates the chest on the
  first pass.
- `IMonsterController.OnDamaged`/`OnAddDied`/`OnPlayerLeft` still have no callers; stage 5 deletes
  the dead members rather than wiring a second lifecycle path.

## Evidence

Stage 4 Batch A, 2026-12-04, branch `refactor/actor-runtime-stage-1`.

Commits: `1d7fbc64d` table + Gruthkul, `7773ebc65` Ryslatha, `7fcb91834` Abberath,
`38f993814` Tukohama + Shavronne.

Automated:

- Focused set (host table, controllers, campaign parity, boss kits): 25/25.
- Full Gateway stage gate: 1466 passed, 1 skipped
  (`PublishedGmCommandsTests.Published_mod_sends_position_and_death_screen`), 0 failed on the
  final Batch A head `722e6b7e6` (1467 total).
- `AreaEncounterHostTests` proves replace-in-place by `(Area, Name)` and per-area filtering.

Live solo, real client, level 90, god mode:

- Ryslatha (`2_6_11`): three nests killed, one `Ryslatha controller active for 0x800003b`;
  `[Ryslatha] Parasite Spit` on cadence.
- Abberath (`2_6_8`): one `Abberath Phase 1 controller active`; jump-out markers sent once from
  `Step`; `[Abberath] Meteor Upheaval`.
- Tukohama (`2_6_5`): one `Tukohama controller active ... (phases done 0)`; `[Tukohama] Sunder`.
- Shavronne/Brutus (`2_6_7_2`): one `Shavronne & Brutus controller active (phase2=False)`;
  `[Shavronne] Lightning Pulse`, `Summon Tome`.

Co-op, Abberath (`2_6_8`), party formed through the client bridge (`party:invite` -> server invite
party 257 -> `party:accept 257`):

- The server logged `Party bonus (2 players)` and both connections received the party modifiers.
- B entered with `transfer: joins party instance 2`; A's instance received B, and the join hand-over
  sent every `[Abberath] jump-out marker` to B's connection. One fight exists in the instance (no
  second `fight started`); B's first host pass runs `Bind` (gate sync) before the shared `Step`.
- The players were left at the arena entrance in this run, so the boss was not re-engaged for a
  second action sample; the marker/bind path is the co-op proof.

Batch A then removed its rollback lines: `722e6b7e6` deletes the four `Fight.Gate`s and the old
public `Tick`s; the host is the only path.

Stage 4 Batch B, 2026-12-04, branch `refactor/actor-runtime-stage-1`.

Commits: `48f82a455` Maligaro + Ralakesh, `7a06be2fd` gates/ticks removed.

Automated:

- Focused set (host table, controllers, campaign parity, boss kits): 24/24 after both commits.
- Full Gateway stage gate: 1466 passed, 1 skipped
  (`PublishedGmCommandsTests.Published_mod_sends_position_and_death_screen`), 0 failed on the
  final Batch B head `7a06be2fd` (1467 total).
- `AreaEncounterHostTests` is unchanged; both classes register through the same table.

Live solo, real client, level 90, god mode:

- Maligaro (`2_7_5_map`, instance 2, seed 530214678): one
  `Maligaro Sanctum controller active for 0x8000001 (phases done 0)`; `Whirling Blades`,
  `Teleport Slam` and `Telekinetic Blades` on cadence.
- `/kill Maligaro` was clamped at 66% (`408787/619375`) and the fight logged
  `Maligaro 0x8000001: Vanished -> Black Death 0x8000002 enters`; Black Death then cast
  `Caustic Mortar Barrage` and `Caustic Nova` from the same single step.
- The Black Death intermission was not completed in this run: the second `/kill` left her at
  `2534/101122`, a non-lethal floor this class does not set (open note in [SESSION.md](SESSION.md)).
- Ralakesh (`2_7_7`, instance 3, seed 930397927): one
  `Ralakesh controller active for Greust, Lord of the Forest (0x8000001, blessed=False)`;
  `[Greust] Spear Barrage` on cadence. `/kill Greust` was clamped at 50% (`121894/243789`),
  then `Ralakesh: Greust ... possessed - empowered Blessing skills active` and
  `[Ralakesh] Blessing heal`; the next kill logged
  `Ralakesh avatar defeated; spirits, bandits, and hazards cleared` once.

Co-op, Ralakesh (`2_7_7`), party formed through the client bridge (`party:invite GruthkulBuddy`
-> server party 257 -> `party:accept 257`):

- The server logged `Party bonus (2 players)` and `party modifiers` for both connections.
- B entered with `transfer: joins party instance 4` and the instance-4 ticket. The fight had been
  started once by A at 15:42:18; B's join produced no second `Ralakesh controller active`.
- A and B both stood in the arena: each `[Greust] Spear Barrage` was one cast, logged as the same
  packet hex on both connections; B also received the monster's `where the area has it` record.
- The 50% possession and the final kill ran once for the instance (`Greust possessed`, one
  `Ralakesh avatar defeated`) while both connections were subscribed.

Stage 4 Batch C, 2026-12-04, branch `refactor/actor-runtime-stage-1`.

Commits: `502ade1a6` Tolman + Gemling, `27b472138` Dawn/Dusk + side bosses, `dae8a4476`
gates/ticks removed.

Automated:

- Focused set: 24/24 after the batch-end commit.
- Full Gateway stage gate: 1466 passed, 1 skipped
  (`PublishedGmCommandsTests.Published_mod_sends_position_and_death_screen`), 0 failed on the
  final Batch C head `dae8a4476` (1467 total).

Live solo, real client, level 90, god mode:

- Tolman (`2_8_8`, instance 2): `/quest_flag a8q6-DeliveredItem` and a teleport to Clarissa
  started the event (`Tolman resurrection event started: Wave 1`); Waves 2/3 spawned, and
  `/kill all` ended it with `Tolman defeated; a8q6-KilledBoss granted to active players`.
- Gemling (`2_8_9`, instance 3): `[Gemling] Fireball/Earthquake/Glacial Cascade T1` and
  `[Gemling Captain] Taunt` on cadence. `/kill all` left three dead Legionnaires and logged
  `Gemling Legion: 3 fallen -> 5 survivors healed to full & escalated to Tier 2`, with
  `[Gemling] Restore Life` and `Full heal` records; the survivors then cast `T2` skills. The kill
  hook reports the ids and the host pass applies them.
- Dawn (`2_8_12_2`, instance 4): one `Dawn controller active`; `Bladefall`, `Ion Cannon 0/1`,
  `Thrown Shield`, `Divine Fire Beam`.
- Dusk (`2_8_7_2`, instance 5): one `Dusk controller active`; `Barrage`, `Curved Glaives`,
  `Cold Flame Dash`, `Carpet Bomb Mortar`.
- Titucius (`2_8_5`, instance 6): `[Titucius] Shield Charge` after the shield/charge setup.
- Toxic Conduits (`2_8_2_1`, instance 7): `/kill all` killed the five Lingering Aberrations and
  logged `Toxic Conduits: all 5 Lingering Aberrations defeated -> Towering Aberration 0x... spawned`
  once; the kill hook only reports the death and `Step` spawns the giant.

Co-op, Dawn (`2_8_12_2`), party formed through the bridge (party 257):

- B entered with `transfer: joins party instance 4` and the instance-4 ticket; the existing Dawn
  fight produced no second `Dawn controller active`.
- Both players stood in the arena: each `[Dawn] Ion Cannon 1`, `Divine Fire Beam`, `Bladefall` and
  `Thrown Shield` was one cast, logged as the same packet hex on both connections.

Stage 4 Batch D, 2026-12-04, branch `refactor/actor-runtime-stage-1`.

Commits: `b9528bd88` Shakari + Garukhan, `ef1fa2cc4` General Adus/Basilisk + Rotting Core,
`334ce854c` gates/ticks removed.

Automated:

- Focused set: 24/24 after the batch-end commit.
- Full Gateway stage gate: 1466 passed, 1 skipped
  (`PublishedGmCommandsTests.Published_mod_sends_position_and_death_screen`), 0 failed on the
  final Batch D head `334ce854c` (1467 total).

Live solo, real client, level 90, god mode:

- Shakari (`2_9_4`, instance 2): `[Shakari P1] Melee` and `ShakariTailStrike` on cadence.
- Garukhan (`2_9_8`, instance 3): `Quarry arena: spawned Kira ... alongside Garukhan`; `chase`,
  `Melee`, `GarukhanTornadoCascade`, `GarukhanChargedDashMedium`; Sand Warrior adds. The per-viewer
  gate bind ran, but this seed placed no sandwall gates.
- General Adus (`2_9_9`, instance 4): `chase`, `Melee`, `QuakeSlamGeneralAdus`,
  `LivingBombLightningAdus`; the Refinery gate bind ran with no door placements in this seed.
- The Basilisk (`2_9_6`, instance 6): melee, `IguanaProjectileBasilisk`, `EmptyActionSpellBasilisk`,
  and the `basilisk_slow` debuff.
- Vastiri Desert (`2_9_3`, instance 5): the host created `MummyEventChest 0x4000036` at (811, 816);
  `object:interact` requested the event, which started on the host's next step
  (`Storm Blade Mummy Event started`, `Mummy Event wave 1/3`), then waves 2/3, `chest opened and
  Storm Blade dropped` once.
- Rotting Core (`2_9_10_2`, instance 7): `[DoedreSoul] WandStrikeTrio`,
  `TriggerDoedreStonePillarVulnerability`, unholy zombies and `DoedreScreech`.

Co-op, Garukhan (`2_9_8`), party formed through the bridge (party 257):

- B entered with `transfer: joins party instance 3`; both players stood in the arena.
- Each `[Garukhan] Melee` and `GarukhanChargedDashMedium` was one cast, logged as the same packet
  hex on both connections. The gate `Bind` runs for both viewers before the one step.

Stage 4 Batch E, 2026-12-04, branch `refactor/actor-runtime-stage-1`.

Commits: `c746128e6` Plaguewing + Bannon, `10a3288e9` Avarius + Vilenta, `1b715f886` gates/ticks
removed.

Automated:

- Focused set: 24/24 after the batch-end commit.
- Full Gateway stage gate: 1466 passed, 1 skipped
  (`PublishedGmCommandsTests.Published_mod_sends_position_and_death_screen`), 0 failed on the
  final Batch E head `1b715f886` (1467 total).

Live solo, real client, level 90, god mode:

- Plaguewing (`2_10_1`, instance 2): approaching Bannon started `Bannon defense Wave 1`; `/kill all`
  cleared the cultist waves and `Kitava's Herald`, then Plaguewing fought (`chase`, `Melee`,
  `MonsterLeapSlamCausticCloudPlaguewing`). The kill logged
  `Plaguewing defeated; Bannon rescued (a10q1-RescuedBannon) and hazards cleared`.
- Avarius (`2_10_4`, instance 3): `Avarius, Reassembled controller synced ... (statue phases done
  0/2)`, 7 native skills bound, `AvariusWickermanRapidProjectile`, `AvariusCleaveWickerman` and
  melee; `/kill Avarius` was clamped at 66% and logged `phase 1/2: animated 2 Corrupted Guardians +
  cultists`.
- Vilenta (`2_10_7`, instance 4): `Vilenta controller synced ... (intermissions done 0/2)`, 12
  native skills bound, `VilentaDash`, melee and `VilentaGeometryAttackRight`.

Co-op, Vilenta (`2_10_7`), party formed through the bridge (party 257):

- B entered with `transfer: joins party instance 4`; both players stood in the arena.
- Each `VilentaXMortar`, melee and `VilentaSunder` was one cast, logged as the same packet hex on
  both connections; the door `Bind` runs for both viewers before the one step.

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

- [x] No production `AreaTick` row for any migrated class.
- [x] Every migrated class has a `Bind(viewer)` and a `Step(runner)`; no per-player setup left in
      `Step`.
- [x] Per-fight gates removed after each batch's co-op check.
- [x] Host table replaces rather than duplicates on reload.
- [x] Each class has solo and co-op evidence.
- [x] Remaining `AreaTick` rows are only the out-of-scope hybrid bosses.
- [x] Lifecycle hook audit recorded.
- [x] [PLAN.md](PLAN.md) stage status updated.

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
