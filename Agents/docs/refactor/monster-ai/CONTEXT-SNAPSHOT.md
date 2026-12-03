# Monster AI refactor — context snapshot

Snapshot: 2026-12-03, branch `ai`, HEAD `4deca39ce`.
Use this file first after a context compression, a hand-off, or a long pause.
It links to the detailed stage files; it does not replace them.

## 1. Where we are

| Stage | State | File |
|---|---|---|
| 0. Safety net | Done | [`01-safety-net.md`](01-safety-net.md) |
| 1. Blackboard and state | Done (model + write mirror) | [`02-blackboard-state.md`](02-blackboard-state.md) |
| 2. Perception and targeting | Done | [`03-perception-targeting.md`](03-perception-targeting.md) |
| 3. Planner and intents | Done | [`04-planner-intents.md`](04-planner-intents.md) |
| 4. Ability selector | Done | [`05-ability-selector.md`](05-ability-selector.md) |
| 5. Controller registry | Done | [`06-controller-registry.md`](06-controller-registry.md) |
| 6. Phases and timeline | Done | [`07-phases-timeline.md`](07-phases-timeline.md) |
| 7. Scheduler and ownership | In progress (soak passed; AreaAis removal left) | [`08-scheduler-ownership.md`](08-scheduler-ownership.md) |
| 8. AI LOD and performance | Planned | [`09-ai-lod-performance.md`](09-ai-lod-performance.md) |
| 9. Debug and tests | Planned | [`10-debug-tests.md`](10-debug-tests.md) |
| 10. Cleanup and validation | Planned | [`11-cleanup-validation.md`](11-cleanup-validation.md) |

Stage 3 is closed. `PlanMonsterAi` is a two-line facade, the pass is split into
phases, and movement and action intents are wired. Stage 4 (ability selector) is
done: the ability model, ordered policies, legacy/utility seam, and parity
corpus are landed. `PlanMonsterKitChoice` and the blocked-shot call use
`MonsterAbilitySelection` behind `Game_AI_NEXT`; legacy remains the default.
Full suite is green in both flag modes (1 438 passed, 1 skipped, known Scarab
flake excluded); `PerfBench planner` is below baseline (~0.71 ms vs ~1.04 ms).
Stage 5 (controller registry) is done. Stage 6 (phases and timeline) is done.
Stage 7 (scheduler and ownership) is in progress: `AreaAiScheduler`,
`IntentExecutor`, and `MonsterIntentQueue` are landed with ownership tests.
An area-owned scheduler runs before the per-player pass and registers hostile
spawns, but it only heartbeats `NextThinkAt`; decisions and packets are still
produced by the old path. At `Game_AI_NEXT=1`, the area executor starts and owns
the swing task; it releases the generation when the task ends, and the new path
has no `_ =`. A target change cancels executor ownership once, beside the
existing `ActionGeneration++`. One-hour live soak and full suite are green; the
remaining Stage 7 work is removing per-player `AreaAis` for the new mode.

Live one-hour soak 2026-12-03 under `Game_AI_NEXT=1` (regular client
`AgentTest`, `1_1_1`, 45 bodies at peak): `scheduler=26 started=35465
completed=35457 rejected=0 cancelled=0 active=8 pending=8 invariant=ok`.
`Game_TRACE=ai` logs the ownership line every 600 frames. The nullifier client
is incompatible with this build; a regular client was used. Full Gateway suite
after the live changes is 1 438 passed, 1 skipped in both flag modes.

## 2. Code map (post Stage 3)

New production files:

- `Modules/Core/Game/Monster/MonsterAiFlags.cs`
  - `Game_AI_NEXT`; default `0`.
  - `MonsterAiNextForced` test seam.
- `Modules/Core/Game/Monster/MonsterBrain.cs`
  - `MonsterState`, `MonsterActionPhase`, `MonsterAction`, `MonsterBrain`,
    `MonsterBrains` (`RuleTable<SpawnedMonster, MonsterBrain>`),
    `MonsterBrainObservation`.
- `Modules/Core/Game/Monster/MonsterTargeting.cs`
  - `MonsterTargetContext`, `ITargetSelector`;
  - `LegacyTargetSelector`, `NearestTargetSelector`, `DecoyTargetSelector`,
    `TauntTargetSelector`, `CompositeTargetSelector`, `DefaultTargetSelector`;
  - `MonsterTargetPriority`, `ChangeTarget`.
- `Modules/Core/Game/Monster/MonsterPerception.cs`
  - `CanSee`, `Visible`, `NearestLiving`.
- `Modules/Core/Game/Monster/MonsterIntents.cs`
  - `MonsterOrderIntent` / `MonsterActionIntent`;
  - `MonsterIntents.FromPlan`, `ActionsFromPlan`, `PreludeFromPlan`.
- `Modules/Core/Game/Monster/MonsterOrderPresenter.cs`
  - lockstep placement, sequence selection, order packets.
- `Modules/Core/Game/Monster/MonsterPlanPhases.cs`
  - `MonsterPlanStep`, `MonsterTargetPhaseResult`,
    `MonsterAbilityPhaseResult`;
  - eligibility, target, kit, leash, state, minion, special, ranged/swing,
    melee, surround phases.
- `Modules/Core/Game/Monster/MonsterAiPass.cs`
  - the pass setup and the ordered phase calls.
- `Modules/Core/Game/Monster/AreaAiScheduler.cs`
  - version-guarded per-brain priority queue; dead bodies unregister.
- `Modules/Core/Game/Monster/IntentExecutor.cs`
  - one active action per monster; contact/cancel once.
- `Modules/Core/Game/Monster/MonsterIntentQueue.cs`
  - per-monster ordered intent queue.
- `Modules/Core/Game/Monster/MonsterEncounterTimeline.cs`
  - `TriggerKind`, `Trigger`, `TriggerContext`;
  - `PhaseDefinition`, `PhaseController`, `TimelineEvent`, `EncounterTimeline`;
  - `EncounterAction`, `AddWave`, `ArenaEffect`, `TargetSelectorKind`.
- `Modules/Core/Game/Monster/BossEncounter.cs`
  - shared base over `PhaseController` and `EncounterTimeline`.
- `Modules/Core/Game/Monster/MonsterControllers.cs`
  - `IMonsterController`, `MonsterControllerContext`,
    `PredicateMonsterController`, `AtlasBossController`,
    `KingInMistsController`.
  - `MonsterControllers.For` (cached, disjoint owner) and
    `MonsterControllers.SkillsFor` (old `??` chain in registry order).
- `Modules/Core/Game/Monster/MonsterAbilities.cs`
  - `AbilityDefinition`, `MonsterAbilityContext`, `MonsterAbilitySlot`,
    `Consideration`, `AbilityChoice`;
  - `LegacyAbilitySelector` and `UtilityAbilitySelector`;
  - `IAbilityPolicy`: teleport opener, default burst, melee walk-up.
  - `MonsterAbilityConsiderations` gates.
  - `MonsterAbilitySelection.Select` is the planner seam; legacy is the default,
    utility is behind `Game_AI_NEXT`.
  - Both selectors share the `BossKits` preludes (`Opener`, `Burst`, `WalkUp`,
    fallback) so kit state is spent once.

Touched existing files:

- `Modules/Core/Game/Monster/Monsters.cs`
  - `PlanMonsterAi` is now:
    ```csharp
    public static MonsterAiPlan PlanMonsterAi(Player player, MonsterAiCadence cadence, double now) =>
        MonsterAiPass.Run(player, cadence, now);
    ```
  - hostile spawn registers with the area scheduler; executor-owned swing has
    no `_ =` on the new path.
- `Modules/Core/Game/Monster/SharedMonsters.cs`
  - `MonsterTargetsLocked` selects `DefaultTargetSelector` behind
    `Game_AI_NEXT`, legacy otherwise.
- `Modules/Core/Game/Monster/MonsterAiSystem.cs`
  - `SendMonsterAiPlan` and `MonsterAiActions` consume intents;
  - per-area `SchedulerFor`/`ExecutorFor`;
  - `monster scheduler` area system and `TraceOwnership`.
- `Modules/Core/Game/Monster/MonsterTargeting.cs`
  - `ChangeTarget` cancels executor ownership once, beside `ActionGeneration++`.
- `Modules/Core/Game/Monster/CampaignBossHelpers.cs`
  - `NearestLivingTarget` delegates to `MonsterPerception.NearestLiving`.

New tests:

- `tests/GameServer.Gateway.Tests/MonsterAi/MonsterAiHarness.cs`
- `tests/GameServer.Gateway.Tests/MonsterAi/MonsterAiCharacterizationTests.cs`
- `tests/GameServer.Gateway.Tests/MonsterAi/MonsterBrainTests.cs`
- `tests/GameServer.Gateway.Tests/MonsterAi/MonsterTargetingTests.cs`
- `tests/GameServer.Gateway.Tests/MonsterAi/MonsterIntentsTests.cs`
- `tests/GameServer.Gateway.Tests/MonsterAi/MonsterAbilitySelectorTests.cs`
- `tests/GameServer.Gateway.Tests/MonsterAi/MonsterControllerTests.cs`
- `tests/GameServer.Gateway.Tests/MonsterAi/MonsterEncounterTimelineTests.cs`
- `tests/GameServer.Gateway.Tests/MonsterAi/MonsterAiParityTests.cs`
- `tests/GameServer.Gateway.Tests/MonsterAi/AreaAiSchedulerTests.cs`
- `tests/GameServer.Gateway.Tests/MonsterAi/IntentExecutorTests.cs`
- `tests/GameServer.Gateway.Tests/MonsterAi/MonsterIntentQueueTests.cs`

## 3. Current behavior

- `Game_AI_NEXT=0`: legacy target selector, legacy ability selector, legacy
  brain mirror off by default.
- `Game_AI_NEXT=1`: `DefaultTargetSelector` (decoy → taunt → priority-aware
  nearest), `UtilityAbilitySelector` for kit choice, brain observation/write
  mirror on.
- `MonsterAbilitySelection.Select` is the ability seam in
  `PlanMonsterKitChoice` and the blocked-shot branch.
- `MonsterControllers.For` is the scripted-controller seam;
  `MonsterControllers.SkillsFor` is the old scripted skill chain.
- Spawn calls `controller.Bind` once; Atlas and King have adapters. Atlas tick
  now goes through `AtlasBossController.Tick`; the other controllers still run
  their existing area ticks.
- `PlanMonsterAi` always runs through `MonsterAiPass`.
- `AreaAiScheduler` is one per `GameArea`, registered as a `monster scheduler`
  system before the per-player AI pass. It currently only heartbeats
  `NextThinkAt`; it does not plan or send.
- Hostile spawns register brain + body + object id; the scheduler drops dead,
  zero-life, or removed bodies.
- At `Game_AI_NEXT=1`, `MonsterAiActions` starts swing tasks through
  `IntentExecutor`; the executor owns the task and generation, and target
  changes call `CancelOwned` once (beside `ActionGeneration++`). There is no
  `_ =` in this new swing path.
- `MonsterIntentQueue` and `AreaAiScheduler` are model seams; `AreaAis` still
  runs the actual per-player decision pass.
- Boss `NearestLivingTarget` always runs through
  `MonsterPerception.NearestLiving`; that change is behavior-preserving and is
  not behind the flag.
- No production packet bytes are intentionally changed by stages 0–7 refactors.

## 4. Important nuances and lessons

1. **`RuleTable`, not raw `ConditionalWeakTable`.**
   `MonsterBrains` must stay in a `RuleTable` so module unload clears it.
   `RuleTableUsageTests` caught the raw CWT and is a hard gate.
2. **`ChangeTarget` reset semantics.**
   - A forced decoy/taunt change resets even when `Target` was `null`.
   - A normal nearest change resets only when it replaces an existing target.
   - `LockstepMonsterTests` caught this difference; `forceReset` preserves it.
3. **Target reach is not just AggroRange.**
   `NearestTargetSelector` uses the legacy reach:
   notice range when not aggroed, AggroRange for a live target, leash range when
   the old target is gone.
4. **`TargetMargin` is 15 cells** and is `internal` so selectors share it.
5. **Boss nearest target has no line-of-sight test.**
   `MonsterPerception.NearestLiving` deliberately does not call `CanSee`; adding
   LOS would change boss behavior. `CanSee` is the stricter query.
6. **Order of intents matters.**
   Movement orders: Move, Chase, Leg, MoveLeg.
   Actions: BossBar, Swing, ArrivedSwing, MinionSwing, WeaponSwing, DecoySwing.
   Prelude: Ailment, EndAction, before orders.
   The presenters preserve the old order; do not sort them.
7. **`MonsterAiPass` owns the blocker frame.**
   `using var blockers = player.BeginMonsterBlockerFrame(now)` stays in the pass;
   do not return the frame or dispose it early.
8. **`MonsterPlanStep` is the phase context.**
   Phases mutate through it; do not add a second context type without a reason.
9. **Known pre-existing flake.**
   `ScarabEncounterTests.Scarab_encounters_use_generated_shrines` sometimes fails
   with `AttackSpeedPlusPct 35 vs 20`. It fails even with the AI test classes
   excluded and passes alone; it is not caused by this refactor. Stage gates
   exclude only that test and record it.
10. **Ability selection is parity-first.**
    `UtilityAbilitySelector` mirrors the legacy tier → used-time → first-effect
    rank exactly; `MonsterAbilityPolicies.Allows` owns the Arakaali phase
    restriction. Do not tune weights before the controller boundary is stable.
    `Select` is allocation-free; `AbilityChoice` is the opt-in trace path.
11. **Build state.**
    `dotnet build GameServer.slnx` is green: 0 errors, 0 warnings.
12. **Stage 7 is not closed yet.**
    Scheduler and executor are real, but decisions still come from the
    per-player `AreaMonsterAi`/`AreaAis` pass. Do not delete `AreaAis` until the
    area-owned planner slice is done and parity is re-run.
13. **Executor invariant.**
    `Started == Completed + Cancelled + ActiveCount` must hold.
    `Game_TRACE=ai` logs it every 600 area frames. One-hour live soak:
    `started=35465 completed=35457 rejected=0 cancelled=0 active=8
    invariant=ok`.
14. **Executor counters are live evidence, not tuning knobs.**
    `Rejected` should stay 0 in a normal fight; `Cancelled` should track real
    target changes. `Pending` is the in-flight task count.
15. **Nullifier is incompatible with the current client build.**
    `Null buffer destructor 0x142bc4a10 code differs from 3.29.3c`. Use a
    regular session/default client for live checks. Python 311 has frida
    17.9.1; Python 313 does not.
16. **Live client smoke does not replace the one-hour soak.**
    The one-hour result above is the stage evidence. A short smoke only shows
    that the path starts and swings.

## 5. Test and build commands

Build once:

```powershell
dotnet build GameServer.slnx
```

Fast loop after every slice (about 8 seconds, 118 tests):

```powershell
dotnet test tests\GameServer.Gateway.Tests\GameServer.Gateway.Tests.csproj --no-build `
  --filter "FullyQualifiedName~LockstepMonsterTests|FullyQualifiedName~MonsterTargetingTests|FullyQualifiedName~MonsterBrainTests|FullyQualifiedName~MonsterAiCharacterizationTests|FullyQualifiedName~MonsterAiParityTests|FullyQualifiedName~MonsterIntentsTests|FullyQualifiedName~MonsterAbilitySelectorTests|FullyQualifiedName~MonsterControllerTests|FullyQualifiedName~MonsterEncounterTimelineTests|FullyQualifiedName~AreaAiSchedulerTests|FullyQualifiedName~IntentExecutorTests|FullyQualifiedName~MonsterIntentQueueTests|FullyQualifiedName~BossKitsTests|FullyQualifiedName~MonsterKitsTests|FullyQualifiedName~CampaignActs6To10ParityTests|FullyQualifiedName~AtlasBossDriveTests"
```

Flag-on fast loop:

```powershell
$env:Game_AI_NEXT='1'
try {
  dotnet test tests\GameServer.Gateway.Tests\GameServer.Gateway.Tests.csproj --no-build `
    --filter "FullyQualifiedName~LockstepMonsterTests|FullyQualifiedName~MonsterTargetingTests|FullyQualifiedName~MonsterBrainTests|FullyQualifiedName~MonsterAiCharacterizationTests|FullyQualifiedName~MonsterAiParityTests|FullyQualifiedName~MonsterIntentsTests|FullyQualifiedName~MonsterAbilitySelectorTests|FullyQualifiedName~MonsterControllerTests|FullyQualifiedName~MonsterEncounterTimelineTests|FullyQualifiedName~AreaAiSchedulerTests|FullyQualifiedName~IntentExecutorTests|FullyQualifiedName~MonsterIntentQueueTests|FullyQualifiedName~BossKitsTests|FullyQualifiedName~MonsterKitsTests|FullyQualifiedName~CampaignActs6To10ParityTests|FullyQualifiedName~AtlasBossDriveTests"
} finally { Remove-Item Env:Game_AI_NEXT }
```

Stage gate (about 5–9 minutes, only at stage boundaries):

```powershell
dotnet test tests\GameServer.Gateway.Tests\GameServer.Gateway.Tests.csproj --no-build `
  --filter "FullyQualifiedName!~ScarabEncounterTests.Scarab_encounters_use_generated_shrines"
```

Performance baseline:

```powershell
dotnet run -c Release --project scripts/perf/PerfBench -- planner
dotnet run -c Release --project scripts/perf/PerfBench -- busy
```

## 5b. Live runbook

Start the stack and regular client (never a second client outside `live.ps1`):

```powershell
$env:Game_AI_NEXT='1'
$env:Game_TRACE='ai'
.\scripts\dev\live.ps1
```

`live.ps1` requires Python for the bridge; Python 311 has frida:
`C:\Users\hk222\AppData\Local\Programs\Python\Python311`. Add it to `PATH`
before `control.ps1`/`live.ps1` session work.

Login and play through the bridge (default client, no `-Session`):

```powershell
"agent1234" | python scripts\dev\client_control.py login:agent --password-stdin
python scripts\dev\client_control.py character:play:AgentTest
```

The local test account `agent` / `agent1234` and character `AgentTest` live only
in `data/` and must not be committed. `live.ps1 -Stop` stops this checkout's
client and servers.

Live diagnostics added by Stage 7:

- `Game_TRACE=ai` prints `ai ownership ... invariant=ok` every 600 frames;
- `PerfBench planner` remains ~0.71 ms with the flag on;
- `live.ps1 -Only Gateway` restarts the Gateway with new env; the client may
  drop or exit, then use `live.ps1 -ClientOnly` (default client) to reopen it.

## 6. References

### Boss design

- GamesRadar, *How to build a better boss fight* — form follows function,
  complexity ≠ challenge, familiarity, telegraphs, don't make the player
  powerless:
  https://www.gamesradar.com/boss-dissecting-mmo-boss-encounters/
- Game Developer, *Designing for Difficulty: Readability in ARPGs* —
  telegraphing, expectations, pattern chunking, phase changes, modifiers:
  https://www.gamedeveloper.com/game-platforms/designing-for-difficulty-readability-in-arpgs
- Game Design Path, *How to Design a Boss Fight* — boss as a test, three phases,
  telegraph timing, fair challenge:
  https://gamedesignpath.com/blog/how-to-design-a-boss-fight
- SUPERJUMP, *How Boss Design Has Evolved* — fixed vs random attack pools,
  balancing:
  https://medium.com/super-jump/how-boss-design-has-evolved-50929f22af89

### Encounter scripting

- FFXIV forum, *Where is the AI?* — “monitoring program and gambit algorithms”:
  player count, HP/enmity, boss HP, target, elapsed time:
  https://forum.square-enix.com/ffxiv/showthread.php?p=1894024
- SapphireServer PR #997 — encounter timelines, conditions, schedules,
  timepoints, selectors, enrage:
  https://github.com/SapphireServer/Sapphire/pull/997

### Server AI

- SourceGame.Net, *Game Server Tick Architecture* — fixed timestep, tick budget,
  multi-rate updates, AI optimization, pathfinding queue, simulation LOD,
  single-threaded entity ownership:
  https://sourcegame.net/forum/article/37-game-server-tick-architecture-fixed-update-loops-lag-compensation-interest-management-and-perform
- behaviortrees.com, *Behavior Trees vs GOAP vs Utility AI* — authored trees for
  enemies/bosses, utility for competing motives, GOAP for emergence:
  https://behaviortrees.com/learn/behavior-trees-vs-goap-vs-utility-ai
- GameServerFramework README — BT → ECS, boss profile with a 50% phase, think
  intervals, simulation time, BT debug viewer, equivalence tests:
  https://github.com/devforgood/GameServerFramework

### Architecture and refactoring

- Martin Fowler, *Refactoring: This class is too large*:
  https://martinfowler.com/articles/class-too-large.html
- Refactoring Guru:
  - Long Method: https://refactoring.guru/smells/long-method
  - Large Class: https://refactoring.guru/smells/large-class
  - Long Parameter List: https://refactoring.guru/smells/long-parameter-list
  - Divergent Change: https://refactoring.guru/smells/divergent-change
  - Shotgun Surgery: https://refactoring.guru/smells/shotgun-surgery
  - Feature Envy: https://refactoring.guru/smells/feature-envy
  - Comments: https://refactoring.guru/smells/comments
- Alistair Cockburn, *Hexagonal Architecture (Ports & Adapters)*:
  https://alistair.cockburn.us/hexagonal-architecture/
- Gary Bernhardt, *Functional Core, Imperative Shell*:
  https://www.destroyallsoftware.com/talks/boundaries
  and https://seanh.cc/2014/07/27/functional-core-imperative-shell

### Project docs

- Modules and leagues: [`../../dev/modules.md`](../../dev/modules.md)
- Performance and hot paths: [`../../dev/performance.md`](../../dev/performance.md)
- Live testing: [`../../dev/live-testing.md`](../../dev/live-testing.md)
- Review checklist: [`../../dev/review-checklist.md`](../../dev/review-checklist.md)
- Databases: [`../../dev/databases.md`](../../dev/databases.md)

## 7. Next work

Stage 7 is in progress and its soak/parity work is green. The remaining slice
is the big one:

1. Move ordinary monster decisions from the per-player `AreaMonsterAi` pass to
   the area-owned `AreaAiScheduler`.
2. Keep `Game_AI_NEXT=0` on the old path; enable the scheduler path only behind
   `Game_AI_NEXT=1`.
3. Preserve target ownership (`MonsterTargetsLocked`), lockstep placement, and
   packet order.
4. Re-run the fast set in both flag modes, the one-hour soak, and the full
   Gateway suite.
5. Only then remove `AreaAis` for `Game_AI_NEXT=1` and close Stage 7.

Do not tune ability weights yet; the Stage 4 parity corpus is the safety net.
`UtilityAbilitySelector.Select` is allocation-free; `AbilityChoice` is the
opt-in diagnostic path.

## 8. If context is lost

1. Read this file.
2. Read [`PLAN.md`](PLAN.md) and the current stage file.
3. Run `git log --oneline -- Agents/docs/refactor/monster-ai`.
4. Run the fast AI set from section 5.
5. Check `git status`; never commit `Client/`, `data/`, secrets, or unrelated
   untracked files.
6. Continue with the next slice in the current stage; do not start a later stage
   while the current one has a red gate.

## 9. Recent commit spine

```
4deca39ce docs(refactor): record stage 7 one-hour soak and suite
9533a864b refactor(monster-ai): trace executor ownership (stage 7)
cc1662135 test(monster-ai): add synthetic scheduler soak (stage 7)
5afd2eee3 test(monster-ai): add planner parity for next path (stage 7)
861ff585a test(monster-ai): cover cancel-once ownership (stage 7)
50314f1fb refactor(monster-ai): cancel executor ownership on target change (stage 7)
01a6a946c test(monster-ai): cover executor-owned tasks (stage 7)
9f3314863 refactor(monster-ai): let executor own swing tasks (stage 7)
84d6d13cd test(monster-ai): cover generation ownership guard (stage 7)
08fbe6b26 refactor(monster-ai): guard swing dispatch with executor (stage 7)
0675845ac test(monster-ai): cover scheduler area presence (stage 7)
aee3bebc8 refactor(monster-ai): run area scheduler and register spawns (stage 7)
61b624b1c test(monster-ai): cover intent queue drain (stage 7)
7cb3785f5 refactor(monster-ai): add intent queue drain seam (stage 7)
0627a1238 test(monster-ai): cover body-keyed executor ownership (stage 7)
923d30bcc refactor(monster-ai): key executor ownership by monster body (stage 7)
1cf76c3a8 test(monster-ai): cover dead body scheduler removal (stage 7)
9802d039b refactor(monster-ai): track scheduler bodies and drop dead monsters (stage 7)
b23d81edd test(monster-ai): cover per-monster intent queue (stage 7)
aceafebf9 refactor(monster-ai): add per-monster intent queue (stage 7)
f05cf222a test(monster-ai): cover executor ownership and cancel (stage 7)
43ca8961f refactor(monster-ai): add intent executor ownership (stage 7)
c552dfabd test(monster-ai): cover scheduler cadence and unregister (stage 7)
21ff9d40c refactor(monster-ai): add area AI scheduler (stage 7)
1e598e179 test(monster-ai): cover timeline trace text (stage 6)
ae64df66b refactor(monster-ai): add timeline trace descriptions (stage 6)
e1f9a6480 refactor(monster-ai): migrate Gruthkul phase gate to shared model (stage 6)
192e467c3 test(monster-ai): cover phase seek and advance peek (stage 6)
3bcfadc27 refactor(monster-ai): add boss encounter base (stage 6)
5470a3cd8 test(monster-ai): cover phase and timeline triggers (stage 6)
4f5753036 refactor(monster-ai): add phase and timeline model (stage 6)
bbaa680c3 refactor(monster-ai): document controller state policy (stage 5)
0249af85a test(monster-ai): drop controller wrapper assertion (stage 5)
4d8c5b9b5 refactor(monster-ai): remove controller compatibility wrapper (stage 5)
401f9c55a refactor(monster-ai): use registry at internal controller checks (stage 5)
a316d34e3 refactor(monster-ai): route Atlas tick through controller (stage 5)
6d42a191c test(monster-ai): cover King controller resolution (stage 5)
26e9ef339 refactor(monster-ai): add King in the Mists controller bind (stage 5)
89d44aac9 test(monster-ai): cover Atlas controller adapter (stage 5)
5d9af0b96 refactor(monster-ai): add Atlas boss controller adapter (stage 5)
62c68cdfd test(monster-ai): characterize scripted skill chain (stage 5)
85aac3a3c refactor(monster-ai): move scripted skill chain into registry (stage 5)
a86851877 test(monster-ai): characterize controller registry (stage 5)
4f9d9a6eb refactor(monster-ai): add monster controller registry (stage 5)
67f4a8332 docs(refactor): record final planner measurement
```
