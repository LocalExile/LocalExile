# 00 - Context, inventory and Stage 0 gates

Read this before any stage. It records the state the plan was written against so later changes can
be checked against a fixed snapshot instead of memory.

Snapshot: `ai` @ `05a25a7ae` (`docs(monster-ai): keep one final architecture note`). That branch
already contains merge `e0b20dd42` of `upstream/main` @ `4891197d6`. Line numbers below are from that
snapshot; symbol names are the stable reference.

External reading for the decisions in this file: [RESEARCH.md](RESEARCH.md). Use its stage map when
this context is reopened for a later stage; it records the source, the key idea and the limit of each
reference.

## Stage 0 - safety and inventory

### Planning-time checks (done)

- [x] Snapshot commit and branch recorded.
- [x] Folder created on `refactor/actor-runtime-plan`, not on the PR #1889 branch.
- [x] Code inventory and execution-model map below.
- [x] Counts and path references checked against the snapshot.
- [x] No production code, mods or `Mods/` changes in this task.
- [x] `src/GameServer.Patch/Properties/` left untouched (untracked user data).

### Checks to repeat at implementation start

- [ ] `git status --short` is clean apart from known untracked paths.
- [ ] No Gateway/client/soak is running before a build; see
      [live-testing.md](../../dev/live-testing.md).
- [ ] Baseline suites recorded: Data 47/47, Core 568/568, Gateway 1 462 passed / 1 skipped
      (known `ScarabEncounterTests.Scarab_encounters_use_generated_shrines` flake excluded).
- [ ] Baseline `PerfBench planner` / `busy` recorded.
- [ ] The GitHub issue for this refactor is claimed before the first code commit.
- [ ] The PR will need the maintainer's `extra-tests` label if the AI suite is kept; the label
      cannot be self-added.

Implementation does not start until the monster AI PR is merged or explicitly parked, so a failed
experiment cannot contaminate its evidence.

## Execution models in the snapshot

| Family | Driver | State owner | Behavior | Risk |
|---|---|---|---|---|
| Ordinary monsters | `AreaMonsterAiNext` -> `MonsterAiPass` | one `AreaAiScheduler` + `IntentExecutor` per area | reactive planner, kits, movement, swings | low, this is the baseline |
| `AtlasBossFight` family, 15 subclasses | `GameEvents.AreaTick` (`Always`) -> `AtlasBosses.Tick` -> controller -> `TickFight`/`Step` | `Store<InstanceState, Dictionary<uint, AtlasBossFight>>`, per-fight `Gate`, per-fight `players` | authored `Act`/`Intermission`, life gate, shields, arena effects | high |
| Static `*Encounter` family | `GameEvents.AreaTick` per player -> static `Tick` -> `Fight.Step` | `RuleTable` / per-instance `Fight`, per-fight `Gate`, `IsMonsterRunner` | authored phases, adds, hazards, forced states | high |
| King in the Mists | `KingInMists.Begin` -> `_ = new Fight(...).Run()` | one `Fight` per instance | 1 852-line async loop: phases, fetishes, maze, dashes, ritual | very high |
| `BossEncounter` / timeline | unused seam | none in production | model only | low |

### Ordinary runtime (the baseline)

- `Modules/Core/Game/Monster/MonsterAiSystem.cs:29` creates the per-area scheduler and executor.
- `MonsterAiSystem.cs:66` `StartMonsterAi` installs the area systems:
  - `"monster scheduler"` at `AreaPhase.Ai`, order `-1` (`:71`);
  - `"monster ai"` at `AreaPhase.Ai` (`:79`), calling `AreaMonsterAiNext` (`:85`).
- `AreaMonsterAiNext` plans due brains for each player in join order and starts one async send pass
  per area (`runtime.Pass`, `:114`). A pass that is still running makes the next frame skip, so the
  area never overlaps itself.
- `AreaSetup.cs:34` calls `StartMonsterAi` once per area from `GameEvents.AreaStarted`.
- `AreaSystems` runs synchronous functions per frame; a system must not wait
  (`src/GameServer.Gateway/Area/AreaSystems.cs:4,11-24`). Async work is started as an area-owned task,
  exactly as `AreaMonsterAiNext` does.

### Registry and ownership hooks

`Modules/Core/Game/Monster/MonsterControllers.cs`:

- `IMonsterController` at `:15` exposes `Name`, `Matches`, `SkillsFor`, `Bind`, `Tick`,
  `OnDamaged`, `OnAddDied`, `OnPlayerLeft`, `Cleanup`.
- The registry at `:86-102` has 12 rows: 10 `PredicateMonsterController`, 1 `AtlasBossController`,
  1 `KingInMistsController`.
- Only `Bind` (`Monsters.cs:985-987`) and `AtlasBossController.Tick` (`AtlasBosses.cs:659-676`) have
  production callers. `OnDamaged`, `OnAddDied`, `OnPlayerLeft` and `Cleanup` have **no callers**.
- `MonsterPlanPhases.cs:282` excludes every controller variety from ordinary planning:
  `if (MonsterControllers.For(m.Variety) is not null) return false;`. This is a blacklist, not a
  dispatch.

### Atlas path

- `GameModule.cs:320` registers `GameEvents.Always((player, _) => AtlasBosses.Tick(player))`.
- `AtlasBosses.Tick` (`:659`) scans the area's monsters, calls `AtlasBossController.Tick` for Atlas
  varieties and `TickFight` for the remaining Sirus fallback actors.
- `TickFight` (`:679`) creates the fight, calls `Bind(player)` for every connection that reaches the
  tick, then `Step` only for `IsMonsterRunner(player)`, all under `fight.Gate`.
- `AtlasBossFight` (`AtlasBossFight.cs`): `Gate` `:20`, `players` `:23`, `Bind` `:62`, `Step` `:76`,
  `Swing`/`SwingWith` `:124/:129`, fire-and-forget `_ = Run(...)` `:137`.
- State is a per-instance `Store` (`AtlasBosses.cs:722`), so it survives within an instance and is
  reset by module/instance unload.

### Static encounter path

- `Act6To8Encounters.Register` (`Act6To8Encounters.cs:78-139`) and
  `Act9To10Encounters.Register` (`Act9To10Encounters.cs:51-104`) add per-player `AreaTick`
  subscriptions plus `PlayerLeaving`, `MonsterKilled` and `Kill` hooks.
- `GameModule.cs:314-389` adds the direct campaign scripts (Sirus, Doedre, Brine King, Vaal
  Oversoul, Depraved Trinity, Arakaali, Yugul, Solaris/Lunaris, Kitava, Malachai, Dominus, Piety,
  Innocence, Daresso/Kaom, EarlyAct) and then calls the two encounter registries.
- `GameEvents.AreaTick` is per player (`GameEvents.cs:207`); `AreaTickRunner` (`:480`) caches the
  per-player bindings and rebuilds them in `Refresh` (`:496-514`); `RunAreaTick` (`:471`) awaits
  each callback in subscription order. A two-player instance therefore calls the same static `Tick`
  twice; the fight's `Gate` and `IsMonsterRunner` only reduce duplicate stepping.
- `GruthkulEncounter` is representative: `Tick` `GruthkulEncounter.cs:56`, fight gate `:111`,
  `phaseModel` `:122`, `Step` `:153`. `GameModule`/`Act6To8Encounters` registers it at
  `Act6To8Encounters.cs:108`, plus `Leaving` and `CleanupOnUnload`.

### King path

- `KingInMists.Begin` (`KingInMists.cs:254`) starts `_ = new Fight(player, id, m).Run()` (`:262`).
- `Fight` (`:380`) runs `Run` (`:412`) as one long async loop; it owns fetishes, the maze
  (`RunMaze`, `:1800`), dashes, phases and ritual immunity (`:1162`).
- There is no direct test suite for this loop; live evidence is mandatory.

### Shared encounter model (currently unused in production)

- `BossEncounter` (`BossEncounter.cs:6`) is the intended base: `PhaseController` + `EncounterTimeline`,
  `Bind` registers the timeline for debug, `Tick` is abstract. Zero production subclasses.
- `MonsterEncounterTimeline.cs`: triggers `:1-42`, action kinds `:44-87`, timeline event `:89`,
  `PhaseController` `:125`, `EncounterTimeline` `:164`. Zero production instantiations.
- `PhaseController` owns only the phase index; the boss keeps its life gate and state
  (`MonsterEncounterTimeline.cs:121-123`). `EncounterTimeline` owns fired flags.
- `MonsterAiTimelines.Register` is the debug hook used by `BossEncounter.Bind`; `Game.Snapshot`
  already reports the next encounter events.

## Counts

| Item | Count | Where |
|---|---|---|
| Controller registry rows | 12 | `MonsterControllers.cs:86-102` |
| `AtlasBossFight` subclasses | 15 | `AtlasBossFight.cs` family |
| Static `*Encounter` classes | 24 | `Modules/Core/Game/Monster/*Encounter.cs` |
| `Fight` declarations (including partials) | 33 | `Modules/Core/Game/Monster` |
| Production `BossEncounter` subclasses | 0 | - |
| Production `EncounterTimeline` instances | 0 | - |
| Production `PhaseController` users | 1 (Gruthkul, mirror only) | `GruthkulEncounter.cs:122` |

## Shared pieces to reuse

- **Actor body**: `SpawnedMonster` (`Player.cs:394`) owns walk, attack, kit, aggro, target,
  `BusyUntil`, `ActionGeneration`, `SwingGeneration`, `FlinchUntil`, `LifePhases`, mods and stats.
- **Actions**: `MonsterSwing`, `MonsterAreaContact`, `MonsterActionCurrent`, `MonsterReleaseFor`
  in `Monsters.cs` already serve both ordinary and scripted actors.
- **Phase gate**: `src/GameServer.Gateway/World/LifePhaseGate.cs`, used by ordinary and scripted
  bosses.
- **Runner/view**: `IsMonsterRunner` (`SharedMonsters.cs:17`) names the connection whose frame steps
  the area; `ActivePlayers(runner)` (`CampaignBossHelpers.cs:102`) enumerates every viewer.
- **Storage**: `RuleTable`, `Store`, `CleanupOnUnload` survive hot reload and reset on unload.
- **Time**: `AreaTime(player)` / area frame time; no wall clock in decisions.

## Divergences that the refactor must not hide

- **Ownership**: ordinary actors use the area scheduler/executor; scripted actors use per-fight
  gates, per-player ticks and fire-and-forget tasks.
- **Decision shape**: ordinary is plan -> intents; scripted is authored `Step`/`Act`/`Intermission`
  with direct awaited sends.
- **Multi-actor**: bosses own adds, arena objects, effects and per-viewer bars; ordinary actors own
  only their body.
- **Forced states**: immunity shields, teleports, phase gates, entrance grace and form swaps are not
  expressible in the current intent model; the refactor must keep them authored.
- **Registration**: `AreaTick` per player vs the area system list; the registry is an exclusion
  predicate, not a driver.

## Known hazards to design against

1. **Per-player stepping**: `AreaTick` fires once per player. A fight's `Gate` prevents a second
   concurrent `Step`, but the ownership model still depends on connection order and
   `IsMonsterRunner`. The host must make the single owner explicit.
2. **Joining viewers**: if the host only steps the runner, a player who joins later may never be
   bound. `AtlasBossFight.Bind` is idempotent per player; the host must call it for every current
   viewer before the step.
3. **Async systems**: area systems must not wait. The host must start an area-owned async pass and
   skip a frame when the previous pass is still running, like `AreaMonsterAiNext`.
4. **Fire-and-forget actions**: `AtlasBossFight.SwingWith` and `KingInMists.Begin` start tasks that
   mutate the fight after the call returns. The executor must own them, or cleanup must cancel them.
5. **Hot reload**: `RuleTable`/`Store` state is cleared on module unload. A host that caches
   controllers or tasks across unload leaves a stale owner; store the task in the area runtime and
   reset it on drop.
6. **Phase authority**: Gruthkul's `LifePhaseGate` remains authoritative during stages 1-2; the
   `PhaseController` is a mirror until parity is proven. Do not let the mirror advance the gate.
7. **Packet order**: scripted bosses send directly to each viewer; ordinary orders go through the
   presenter. The host must not batch, reorder or deduplicate per-viewer sends.
8. **Test budget**: at most one new major test per stage; the AI suite is the regression suite and
   needs the `extra-tests` label.
9. **Performance**: one area pass that awaits every Atlas fight serially may exceed the 4 ms area
   budget. Measure a boss-scale scene before stage 7.

## Hybrid and unregistered bosses (not migrated by this plan)

These have `AreaTick` scripts but no registry row, or a script plus ordinary body behavior. They
need an audit before a generic host can claim them:

- Dominus (`DominusEncounter`), Malachai (`MalachaiEncounter`), Izaro (`IzaroSkills`/`IzaroIdols`),
  Piety/Lunaris (`PietyLunarisEncounter`), Innocence (`InnocenceEncounter`),
  Daresso/Kaom (`DaressoKaomEncounters`), Solaris/Lunaris (`SolarisLunaris`), Yugul (`Yugul`),
  Kitava Act 5/10, EarlyAct scripts, and the Settlers bosses.
- Sirus has two models: the static `Sirus.Fight` and the Atlas `SirusFight`. The Atlas `Tick` keeps
  the old scan as a fallback for Sirus actors; stage 3 must document which is authoritative per area.
- The plan migrates only the four families above. Hybrid bosses stay on their current path until a
  follow-up plan proves ownership for each.

## Glossary

- **Actor**: a `SpawnedMonster` plus its `MonsterBrain`.
- **Behavior**: the decision source for an actor; reactive planner or authored controller adapter.
- **Encounter**: a scripted multi-actor fight with phases, adds and arena effects.
- **Host**: the area-owned component that runs encounter passes once per area frame.
- **Runner/view**: the connection whose frame steps the area (`IsMonsterRunner`).
- **Owner**: the single component allowed to start, cancel or complete an action or encounter step.

## Decision log

- **D1**: Unify ownership/runtime, not behavior. Keep authored boss code.
- **D2**: No ECS, no universal `Entity`; `SpawnedMonster` stays the actor.
- **D3**: One boss/family per stage; Gruthkul, Atlas, static batches, King.
- **D4**: `LifePhaseGate` remains authoritative until `PhaseController` parity.
- **D5**: The area host replaces per-player `AreaTick` stepping, but per-viewer output stays.
- **D6**: New runtime types are internal; the public `Game` facade and mod binary compatibility do
  not change.
- **D7**: Docs live in this folder on `refactor/actor-runtime-plan`; PR #1889 stays clean.

## Open questions

1. **Area vs instance director**: the area is the simulation owner, but should phase/counter state
   live in `GameArea` or in `InstanceState`? Default: keep existing `Store`/`RuleTable` keys until a
   stage proves the area key is equivalent.
2. **Async action contract**: does the executor need a `Task`-returning action, or can authored
   controllers keep their own `Step` and only route action starts through the executor? Default:
   route starts and cancellations, keep `Step`.
3. **Phase authority handover**: which parity test is strong enough to let `PhaseController` replace
   `LifePhaseGate`? Candidate: Gruthkul phase transition plus one Atlas intermission.
4. **Hybrid bosses**: audit before promising them; they are out of scope here.
5. **Sirus dual model**: document the handoff in stage 3 and do not change it there.
6. **Data authoring**: timelines stay in code for this refactor; moving them to `world.db` is a
   separate change.
7. **Test budget**: one new test per stage unless the maintainer grants more.
8. **Performance target**: define the boss-scale budget in stage 7 from a measured baseline, not a
   guess.

## Test map

| Area | Existing suite |
|---|---|
| Registry parity/disjointness | `tests/GameServer.Gateway.Tests/MonsterAi/MonsterControllerTests.cs` |
| Timeline/phase model | `tests/GameServer.Gateway.Tests/MonsterAi/MonsterEncounterTimelineTests.cs` |
| Atlas driven fights | `tests/GameServer.Gateway.Tests/AtlasBossDriveTests.cs` |
| Act 6-10 parity | `tests/GameServer.Gateway.Tests/CampaignActs6To10ParityTests.cs` |
| Scheduler/executor/intents | `tests/GameServer.Gateway.Tests/MonsterAi/*` |
| Debug/timeline snapshot | `tests/GameServer.Gateway.Tests/MonsterAi/MonsterAiDebugTests.cs` |

The current AI suite command is in [monster-ai.md](../monster-ai.md). Keep it passing; add at most
one test per stage.

## Evidence protocol

For every stage record:

- base and head commits, and the upstream `main` commit tested against;
- the exact suite commands and counts;
- live area, class, level, solo/co-op, and the log lines that prove the stage's claim;
- hot reload result (unload/load, counters reset, fight continues or resets cleanly);
- `PerfBench` numbers when the stage touches a per-frame path;
- rollback commit range.

Evidence belongs in the stage doc; the final PR only summarizes it and links here.
