# Monster AI refactor — context capsule

Status: Active
Last updated: 2026-12-03

This file preserves the context that is easy to lose when the plan is compressed.
Read it before starting or resuming any stage.

**Current state note:** the architecture map and baseline below describe the
*pre-refactor* system. For the post-Stage-3 code map, flags, test commands, and
open work, read [`CONTEXT-SNAPSHOT.md`](CONTEXT-SNAPSHOT.md) first.

## Glossary

| Term | Meaning in this plan |
|---|---|
| **Brain** | Per-monster decision object. Owns state, perception, cooldowns, and the current action. |
| **Blackboard** | Explicit AI state shared by perception, selection, and execution. Replaces scattered flags and timers. |
| **Perception** | What the monster can see, hear, or otherwise know: sight, line of sight, aggro radius, last known position. |
| **Target selector** | Policy that chooses a target: nearest, taunt, decoy, lowest life, highest threat, scripted. |
| **Intent** | Declarative request from the brain: `MoveTo`, `UseAbility`, `Wait`, `Face`, `Flee`, `Return`. No packets. |
| **Executor** | Applies intents to the world: movement, cast, contact, packets, animation. |
| **State machine** | Explicit lifecycle: `Idle`, `Alert`, `Chase`, `Windup`, `Recover`, `Flee`, `Return`, `Dead`. |
| **Utility selector** | Scores ability options by considerations and weights; highest score wins. |
| **Consideration** | One scored input to a utility decision, e.g. range, cooldown, phase, line of sight. |
| **Encounter** | A scripted boss fight: phases, timeline, adds, arena, intermissions. |
| **Phase** | A named part of an encounter with its own abilities, triggers, and exit condition. |
| **Timeline** | Ordered timepoints with conditions, selectors, and actions. Inspired by FFXIV/Sapphire encounter timelines. |
| **Arena director** | Owns adds, hazards, safe zones, portals, and other encounter objects. |
| **AI LOD** | Simulation level of detail: engaged monsters think often, distant or idle ones think rarely or sleep. |
| **Hot reload** | The module reloads without restarting the Gateway. State that must survive lives in framework-owned objects. |
| **Binary compatibility** | Compiled mods keep working against the old `Game` public signatures. |

## Current architecture map

All paths are relative to the repository root.

### Entry and scheduling

- `Modules/Core/Game/Monster/Monsters.cs`
  - `PlanMonsterAi` starts at line ~1263 and is ~553 lines. It decides target,
    aggro, leash, chase, ranged attacks, melee, surround slots, decoys, flinch,
    freeze, minions, and lockstep orders.
  - `SpawnPackMonster` starts at line ~470 and is ~519 lines with 42 parameters.
  - `kingSkills` boss chain is at ~755:
    `Sirus.SkillsFor(...) ?? KitavaActFive.SkillsFor(...) ?? ...`.
  - `IsBossControllerVariety` hard-coded list is at ~1179.
- `Modules/Core/Game/Monster/MonsterAiSystem.cs`
  - `AreaMonsterAi(area, peer)` runs the pass per player.
  - `AreaAis` stores one `MonsterAiCadence` per player.
  - `MonsterAiActions` dispatches swings with fire-and-forget `_ = ...`.
- `Modules/Core/Game/Monster/MonsterAiCadence.cs`
  - One decision step per area frame; repath ~100 ms; attack chase ~200 ms;
    target-change threshold 3 cells; retry 500 ms.

### Ability and kit selection

- `Modules/Core/Game/Monster/BossKits.cs` (~1 363 lines)
  - `ChooseCore` (~line 1139) selects a skill by tier (trigger/special/plain),
    last-used timestamps, `DefaultBurst`, `WalkUpFor`, and `isArakaali`.
  - `KitState` stores walk-up/fight timers, streak count, teleport opener.
  - `AttackFor`, `Shaped`, `SkillsOf`, `StartStates`, `EffectOf`, `Ready`,
    `Consume` are the boss ability plumbing.
- `Modules/Core/Game/Monster/MonsterKits.cs` (~696 lines)
  - Cached kit templates per `(variety, level)` in a `RuleTable`.
  - Builds ordinary monster kits, death skills, auras.
- `Modules/Core/Game/Monster/MonsterCombos.cs` (~1 095 lines)
  - Data-driven `EmptyAction*` clip-event → child-skill combos.
- `Modules/Core/Game/Monster/MonsterKitHooks.cs`
  - Module extension points: effect filters, combo bindings, clip observers,
    action lifecycle observers, state transition providers.

### Boss controllers

- `Modules/Core/Game/Monster/AtlasBossFight.cs` (~309 lines)
  - Base class with `Step`, abstract `Act`, abstract `Intermission`, `Shield`,
    `Move`, `Teleport`, `Swing`.
  - Subclasses: `SirusFight`, `ShaperFight`, `ElderFight`,
    `EldritchBossFights`, etc.
- `Modules/Core/Game/Monster/KingInMists.cs` (~1 852 lines)
  - Nested `Fight` class with `_phase`, `Run`, `PhaseOne`, `PhaseThree`,
    `BlinkAway`, `Strafe`, `ApproachBlink`, `DashBackward`, `StepToward`,
    `Hex`, `Cast`, `Chase`, `Summon`, `SpawnEffect`, `RunMaze`,
    `BecomeTreant`.
- `Modules/Core/Game/Monster/Sirus.cs`, `SirusFight.cs`, `Sirus.Native.cs`
- `Modules/Core/Game/Monster/BrineKing.cs`, `KitavaActFive.cs`,
  `KitavaActTen.cs`, `Arakaali.cs`, `DoedreSewers.cs`, `DepravedTrinity.cs`,
  `IzaroSkills.cs`, `IzaroIdols.cs`, `GoddessOfJustice.cs`,
  `VaalOversoul.cs`, and more.

### Targeting and shared state

- `Modules/Core/Game/Monster/SharedMonsters.cs`
  - `MonsterTargetsLocked` (~line 78) chooses which player's connection acts
    for a monster. It handles target priority, taunt, decoy, companion, and
    golem minions inline.
- `Modules/Core/Game/Monster/MonsterStates.cs`
  - Client `StateMachineData` visibility/transition helpers. This is not the AI
    state machine.
- `src/GameServer.Gateway/World/LifePhaseGate.cs`
  - Life-threshold phase gate only. Good primitive, too narrow for full bosses.
- `src/GameServer.Gateway/Player/Player.cs`
  - `SpawnedMonster` holds runtime AI fields plus data and presentation.

### Scale

| Metric | Value |
|---|---:|
| Files in `Modules/Core/Game/Monster/` | 164 |
| Lines in that folder | ~53 800 |
| Files with `Encounter/Boss/Fight/Act/...` in the name | 59 |
| Files with their own `Tick/Run/Step` controller | ~44 |
| `PlanMonsterAi` | ~553 lines |
| `SpawnPackMonster` | ~519 lines, 42 parameters |
| `BossKits.cs` | ~1 363 lines |
| `ChooseCore` | ~95 lines |
| `KingInMists.cs` | ~1 852 lines |
| `AtlasBossFight` + subclasses | ~300 lines each |
| `threat` mentions in `Monster/*.cs` | 6 |
| `aggro` mentions in `Monster/*.cs` | 162 |
| `Game` partial class | 622 files, ~148 700 lines |

These are facts at the time of writing. Re-measure before and after each stage.

## Invariants

1. **Server authority.** The server decides hits, deaths, cooldowns, and loot.
   The client predicts presentation.
2. **One game time.** Decisions use `AreaTime(player)` / `ProjectileWorldTime`,
   never wall-clock time in AI logic.
3. **Lockstep vs predictive.** Both client modes must produce the same
   authoritative outcome. Lockstep order placement belongs to the presenter,
   not the brain.
4. **Hot reload.** A module reload must not leave AI state pointing at an old
   assembly. Long-lived state lives in `Player`, `Area`, or `InstanceState`.
   Caches use `RuleTable`.
5. **Binary compatibility.** Existing public `Game` signatures stay. New
   implementation types are `internal` unless a mod needs them.
6. **No game rules in Gateway.** `LifePhaseGate` is a general primitive; monster
   rules stay in `Modules/Core/Game`.
7. **No new data files outside the pipeline.** Server-owned data goes to
   `world.db` or the existing data pipeline ([databases](../../dev/databases.md)).
8. **The real client is the oracle.** Protocol behavior is verified in-game and
   in `logs/`, not only in unit tests.

## Baseline metrics

Recorded before stage 0. Re-run after each stage that touches hot paths.

| Measure | How | Baseline |
|---|---|---|
| `PlanMonsterAi` time | `PerfBench planner` | ~1.04 ms per step, 200 monsters, 60 chasing (Release, 2026-10-30) |
| Busy area CPU | `PerfBench busy` | 78–160 ms per game second (Release; Debug ~1.6×) |
| `MonsterSurround.Assign` | `PerfBench planner` breakdown | ~0.48 ms after the 2026-10-30 optimization |
| Lock waits | CPU profile | 3.7 s of lock waits in 25 s in a pack fight (2026-11-18) |
| `Monster/` size | source count | 164 files, ~53 800 lines |
| Boss controllers | source count | ~44 `Tick/Run/Step` files |

Measurement docs:

- [Performance](../../dev/performance.md)
- [Live testing](../../dev/live-testing.md)
- `scripts/perf/PerfBench` scenarios: `planner`, `busy`, `area`, `single`.

## Research summary

Short takeaways. Full links are below.

### Boss design

- A boss is a **test of a skill**, not a damage sponge.
- Three phases: introduction, escalation, desperation.
- Phase triggers include HP, time, adds, destroyed parts, player actions, arena
  events, and boss resources.
- **Telegraphs** are the contract with the player: windup, contact, recovery.
- **Fixed patterns** are readable; **random pools** add replayability but still
  need authored conditions and weights.
- Complexity is not difficulty; cut mechanics that do not read.
- Bosses can be unique through adds, arena control, resources, positioning,
  immunity windows, enrage timers, combos, curses, and forced movement.

Sources:

- GamesRadar, *How to build a better boss fight*:
  https://www.gamesradar.com/boss-dissecting-mmo-boss-encounters/
- Game Developer, *Designing for Difficulty: Readability in ARPGs*:
  https://www.gamedeveloper.com/game-platforms/designing-for-difficulty-readability-in-arpgs
- Game Design Path, *How to Design a Boss Fight*:
  https://gamedesignpath.com/blog/how-to-design-a-boss-fight
- SUPERJUMP, *How Boss Design Has Evolved*:
  https://medium.com/super-jump/how-boss-design-has-evolved-50929f22af89

### Encounter scripting

- FFXIV: a **monitoring program** watches player count, player HP/enmity, boss
  HP, boss target, and elapsed time; **gambit algorithms** switch phases and
  abilities.
- SapphireServer: `EncounterTimelines` with actors, conditions, schedules,
  timepoints, selectors, and enrage.
- The lesson: bosses are authored, data-driven state machines plus timelines,
  not general-purpose planners.

Sources:

- FFXIV forum, *Where is the AI?*:
  https://forum.square-enix.com/ffxiv/showthread.php?p=1894024
- SapphireServer PR #997:
  https://github.com/SapphireServer/Sapphire/pull/997

### Server AI

- Fixed timestep; tick budget; separate update frequencies for movement,
  visibility, AI, pathfinding, and regeneration.
- AI LOD: engaged monsters think often; distant/idle ones think rarely or sleep.
- Pathfinding goes through a queue with a budget.
- One logical owner per entity or zone; cross-entity work goes through messages.
- Decision architectures: FSM/HFSM for lifecycle, behavior trees for authored
  enemies and bosses, utility for competing motives, GOAP only when emergence is
  the design pillar.
- Debug tooling and deterministic tests are part of the architecture, not a
  luxury.

Sources:

- SourceGame.Net, *Game Server Tick Architecture*:
  https://sourcegame.net/forum/article/37-game-server-tick-architecture-fixed-update-loops-lag-compensation-interest-management-and-perform
- behaviortrees.com, *Behavior Trees vs GOAP vs Utility AI*:
  https://behaviortrees.com/learn/behavior-trees-vs-goap-vs-utility-ai
- GameServerFramework README:
  https://github.com/devforgood/GameServerFramework

## North star

```
Mods / other modules
        |
        v
Game.Monsters facade  (public, binary-compatible)
        |
        v
Application services
  MonsterSpawner
  MonsterPopulation
  AreaAiScheduler
  MonsterEncounterRegistry
        |
        v
Domain core (pure, deterministic)
  MonsterBrain
  MonsterPerception
  TargetSelector
  AbilitySelector (utility)
  ActionStateMachine
  EncounterPhaseController / Timeline
        |
        v
Ports
  IMonsterWorld
  IMonsterPublisher
  IGameClock
  IRandomSource
  IMonsterCatalog
        |
        v
Adapters
  AreaMonsterWorld
  NetcodePresenter
  PacketPublisher
  RuleTable caches
```

## What is already good

Keep these:

- `MonsterCatalog.Variety` as a type object.
- `MonsterKits` cached templates in `RuleTable`.
- `MonsterAiCadence` explicit repath/attack cadence.
- `MonsterReleaseFor` / `MonsterClipContact` data-driven contact timing.
- `AtlasBossFight` base class and `LifePhaseGate`.
- `MonsterCombos` and `MonsterKitHooks`.
- RE comments and protocol docs. Do not delete them; move them to the right doc
  or test when the code moves.

## Known risks

| Risk | Mitigation |
|---|---|
| Protocol timing regressions | Golden traces, live client test, feature flag |
| Hot reload breaks | Store long-lived state in framework-owned objects; `RuleTable` caches |
| Mod binary compatibility | Keep `Game` facade; mark old overloads obsolete, do not delete early |
| AI behavior drift | Characterization tests and parity tables before changing algorithms |
| Large mechanical moves obscure behavior | One stage per commit; moves separate from edits |
| Boss uniqueness does not fit the model | Keep an escape hatch for custom C# actions inside the timeline |
| Test harness becomes a second product | Keep it small and focused on AI decisions, not full server emulation |
