# Monster AI refactor — context snapshot

Snapshot: 2026-12-04, branch `ai`, HEAD `9113e77af` (plus the Stage 9 documentation commit).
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
| 7. Scheduler and ownership | Done (accelerated soak; formal 60-minute soak in Stage 10) | [`08-scheduler-ownership.md`](08-scheduler-ownership.md) |
| 8. AI LOD and performance | Done (async path workers deferred) | [`09-ai-lod-performance.md`](09-ai-lod-performance.md) |
| 9. Debug and tests | Done (Core API + replay; `/ai` in gm-commands deferred) | [`10-debug-tests.md`](10-debug-tests.md) |
| 10. Cleanup and validation | Planned | [`11-cleanup-validation.md`](11-cleanup-validation.md) |

Stage 3 is closed. `PlanMonsterAi` is a two-line facade, the pass is split into
phases, and movement and action intents are wired. Stage 4 (ability selector) is
done: the ability model, ordered policies, legacy/utility seam, and parity
corpus are landed. `PlanMonsterKitChoice` and the blocked-shot call use
`MonsterAbilitySelection` behind `Game_AI_NEXT`; legacy remains the default.
Full suite is green in both flag modes (1 441 passed, 1 skipped, known Scarab
flake excluded); `PerfBench planner` is below baseline (~0.75 ms vs ~1.04 ms).
Stage 5 (controller registry) is done. Stage 6 (phases and timeline) is done.
Stage 7 (scheduler and ownership) is done with accelerated live evidence. The
new path runs one area-owned pass with one area cadence, the scheduler is the
think clock, and `AreaAis` is legacy-only. The executor owns swings; target
changes cancel ownership once. The final area-pass build ran a 28-minute
high-concurrency soak with population churn: 14 685 actions, `rejected=0`,
`cancelled=0`, invariant `ok`. The client was then lost inside `frida-agent.dll`
during a bridge churn command, not in the game. The formal one-hour soak on this
final build moves to Stage 10 validation and must not be reported as done.

Area-pass soak 2026-12-03 22:11–22:39 under `Game_AI_NEXT=1` (regular client
`AgentTest`, `1_1_1`, 29 bodies, churn every five minutes):
`scheduler=28 started=14685 completed=14685 rejected=0 cancelled=0 active=0
pending=0 invariant=ok`. Full Gateway suite after the slice is 1 441 passed,
1 skipped in both flag modes.

Stage 8 (AI LOD and performance) is done: `Game_AI_LOD=1` (requires
`Game_AI_NEXT=1`) slows only idle brains (`MonsterAiThink`), wakes them on
damage/wake-zone/pack-alert/engagement, budgets the area pass (`AiTickBudget`,
4 ms) and gates synchronous path requests (`PathRequestQueue`, 32/frame).
Engaged monsters keep the one-step cadence. Fast set is 134/134; the full suite
is 1 454 passed, 1 skipped in both modes. Live smoke: `lod=1 budgetHits=0
invariant=ok` with continuous melee and ranged attacks. Async path workers are
deferred; paths stay synchronous for lockstep.

Stage 9 (debug and tests) is done for the Core API: `Game.Snapshot` reports
state/target/phase/action/next think/cooldowns/timeline events;
`MonsterAiTrace` is an opt-in bounded ring (zero allocation when off) recording
target, state, and ability scores; a deterministic replay reproduces the
stale-swing cancellation. The full-suite run exposed a real executor race
(`PendingTasks` vs a completing task) and it is fixed with one lock. The `/ai`
command in `gm-commands` is deferred: `/ai` is already taken there, and the
LocalExile-Mods checkout has unrelated uncommitted work on `feat/maven-beams`.
A local `/aidebug` script mod proved the API live.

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
- `Modules/Core/Game/Monster/MonsterAiPass.cs`
  - `MonsterAiPass.Run` and the `Frame`/`PlanOne` phase chain;
  - a `clocked` flag for the legacy step gate and a `think` filter for the area
    scheduler.
- `Modules/Core/Game/Monster/AreaAiScheduler.cs`
  - version-guarded per-brain priority queue; dead bodies unregister;
  - `Tick` records the frame's due set and `IsDue` is the pass's filter.
- `Modules/Core/Game/Monster/IntentExecutor.cs`
  - one active action per monster; contact/cancel once.
- `Modules/Core/Game/Monster/MonsterIntentQueue.cs`
  - per-monster ordered intent queue.
- `Modules/Core/Game/Monster/MonsterAiThink.cs`
  - Stage 8 think-interval policy (engaged step; idle 60/120-cell tiers).
- `Modules/Core/Game/Monster/MonsterAiDebug.cs`
  - `MonsterAiSnapshot` and `Game.Snapshot`;
  - `MonsterAiTrace` opt-in bounded ring and `MonsterAiTimelines`.
- `Modules/Core/Game/Monster/AiTickBudget.cs`
  - per-area-frame planning budget; first monster always allowed.
- `Modules/Core/Game/Monster/PathRequestQueue.cs`
  - per-frame synchronous path admission (32/frame); deferred requests are
    retried on the next think.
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
  - per-area `SchedulerFor`/`ExecutorFor`/`RuntimeFor`;
  - `monster scheduler` area system and `TraceOwnership`;
  - `AreaMonsterAiNext` is the area-owned pass; `AreaMonsterAi` is legacy-only.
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
  system before the AI pass. `Tick` opens the frame's due set; it does not send.
- Hostile spawns register brain + body + object id; the scheduler drops dead,
  zero-life, or removed bodies.
- At `Game_AI_NEXT=1`, one area-owned pass (`AreaMonsterAiNext`) plans the
  monsters the scheduler marks due, for the player each monster acts for, then
  sends each player's plan as that player. One area cadence and one serialized
  pass replace per-player `AreaAis`; `AreaAis` remains for `Game_AI_NEXT=0`.
- A monster without a brain entry (minion, scripted actor, anything spawned
  before registration) keeps thinking; `NextThinkAt` is owned by the scheduler
  and is no longer written by the observation mirror.
- At `Game_AI_NEXT=1`, `MonsterAiActions` starts swing tasks through
  `IntentExecutor`; the executor owns the task and generation, and target
  changes call `CancelOwned` once (beside `ActionGeneration++`). There is no
  `_ =` in this new swing path.
- `MonsterIntentQueue` stays the executor seam; `AreaAis` still runs the actual
  per-player decision pass only at `Game_AI_NEXT=0`.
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
12. **Stage 7 is closed with accelerated live evidence.**
    The new path runs one area pass with one cadence and no `AreaAis`; the
    legacy `Game_AI_NEXT=0` path keeps the old per-player pass. The final build
    ran 28 minutes with churn (14 685 actions, clean invariant). The formal
    one-hour soak on this final build is carried into Stage 10 and must not be
    reported as done. Do not change the think interval before Stage 8's parity
    work.
13. **The scheduler owns `NextThinkAt`.**
    `MonsterBrainObservation.Observe` deliberately does not write it. If a new
    writer appears, the due set and Stage 8's intervals become meaningless.
14. **One area pass is serialized.**
    If one player's send is still waiting at a frame gate, the next area pass
    waits too, as the per-player pass waited for its own player. This is the
    intended one-owner-per-area trade-off; co-op live checks must watch for
    added order latency.
15. **Do not build while a live soak runs.**
    The live Gateway hot-reloads module DLLs when `dotnet build`/`PerfBench`
    touches them. A reload clears `RuleTable`s, so the scheduler and executor
    counters reset and the monsters become unregistered (they still think,
    because a missing brain defaults to due). For soak evidence, start the
    stack after the last build and do not build again until it ends.
16. **Executor invariant.**
    `Started == Completed + Cancelled + ActiveCount` must hold.
    `Game_TRACE=ai` logs it every 600 area frames. Earlier one-hour soak:
    `started=35465 completed=35457 rejected=0 cancelled=0 active=8
    invariant=ok`. Final-build 28-minute churn soak:
    `started=14685 completed=14685 rejected=0 cancelled=0 invariant=ok`.
17. **Executor counters are live evidence, not tuning knobs.**
    `Rejected` should stay 0 in a normal fight; `Cancelled` should track real
    target changes. `Pending` is the in-flight task count.
18. **Nullifier is incompatible with the current client build.**
    `Null buffer destructor 0x142bc4a10 code differs from 3.29.3c`. Use a
    regular session/default client for live checks. Python 311 has frida
    17.9.1; Python 313 does not.
19. **The frida bridge can crash the client on repeated attach/detach.**
    `Game.patched.exe` faults inside `frida-agent.dll` (`0xc0000409`, BEX64)
    after enough attach/detach cycles in a fight, as `client_control.py` itself
    documents. Use one resident session (the `--stdio` JSON-lines mode) for
    churn; do not launch a new bridge process per command. The crash is not a
    Gateway failure.
20. **Live client smoke does not replace the one-hour soak.**
    A short smoke only shows that the path starts and swings. The formal hour is
    still the validation gate, even when a 28-minute churn run is recorded as
    accelerated evidence.
21. **LOD only slows idle brains.**
    `MonsterAiThink.Interval` returns the step cadence for `Aggro` or any
    non-`Idle` state. Do not lower an engaged monster's cadence before golden
    traces/protocol comparison: the current stage keeps active combat at one
    step per area frame.
22. **`Game_AI_LOD` requires `Game_AI_NEXT=1`.**
    The interval is applied by the area scheduler. With the legacy per-player
    path the flag has no effect and must not be reported as active.
23. **Wake is an event, not a poll.**
    Player hits, wake-zone entry, pack alerts, reaggro, and post-target
    engagement pull `NextThinkAt` forward. A new slow path that sets aggro or a
    target without calling `MonsterBrains.Wake` will delay that monster by up to
    its LOD interval.
24. **Paths stay synchronous.**
    `PathRequestQueue` is an admission budget, not a worker queue: lockstep
    placement and walk snapshots need the path result in the same pass.
    Requests over 32/frame are retried on the next think, not dropped.
25. **`PerfBench busy` LOD knobs.**
    `Game_PERF_IDLE`, `Game_PERF_IDLE_MIN`, `Game_PERF_IDLE_SPREAD` size the
    idle crowd; `AI thinks per game second` is the deterministic LOD metric,
    CPU is noisy on a shared machine and dominated by the engaged crowd.
26. **Trace off is one static read.**
    `MonsterAiTrace.Enabled` is the only check `ChangeTarget`/the observation
    mirror perform when off; do not build a detail string before it. The
    zero-allocation test guards this.
27. **A dead player stops the area pass.**
    `MonsterAiPass.Run` returns an empty plan when `PlayerLife == 0`, so a dead
    character also records no trace. A "no trace" reply on a dead character is
    expected, not a broken ring.
28. **`/ai` is already a gm-commands name.**
    The Stage 9 verbs must extend that command or use a distinct name. The
    local smoke used `/aidebug`; the official command is a LocalExile-Mods PR.
29. **Executor bookkeeping is locked.**
    Send tasks complete on their own threads; `PendingTasks`, `Start`,
    cancellation, and completions share one lock. A new mutation of
    `active`/`pending` outside it reopens the full-suite flake.

## 5. Test and build commands

Build once:

```powershell
dotnet build GameServer.slnx
```

Fast loop after every slice (about 8–10 seconds, 134 tests):

```powershell
dotnet test tests\GameServer.Gateway.Tests\GameServer.Gateway.Tests.csproj --no-build `
  --filter "FullyQualifiedName~LockstepMonsterTests|FullyQualifiedName~MonsterTargetingTests|FullyQualifiedName~MonsterBrainTests|FullyQualifiedName~MonsterAiCharacterizationTests|FullyQualifiedName~MonsterAiParityTests|FullyQualifiedName~MonsterIntentsTests|FullyQualifiedName~MonsterAbilitySelectorTests|FullyQualifiedName~MonsterControllerTests|FullyQualifiedName~MonsterEncounterTimelineTests|FullyQualifiedName~AreaAiSchedulerTests|FullyQualifiedName~IntentExecutorTests|FullyQualifiedName~MonsterIntentQueueTests|FullyQualifiedName~MonsterAiDebugTests|FullyQualifiedName~BossKitsTests|FullyQualifiedName~MonsterKitsTests|FullyQualifiedName~CampaignActs6To10ParityTests|FullyQualifiedName~AtlasBossDriveTests"
```

Flag-on fast loop:

```powershell
$env:Game_AI_NEXT='1'
try {
  dotnet test tests\GameServer.Gateway.Tests\GameServer.Gateway.Tests.csproj --no-build `
    --filter "FullyQualifiedName~LockstepMonsterTests|FullyQualifiedName~MonsterTargetingTests|FullyQualifiedName~MonsterBrainTests|FullyQualifiedName~MonsterAiCharacterizationTests|FullyQualifiedName~MonsterAiParityTests|FullyQualifiedName~MonsterIntentsTests|FullyQualifiedName~MonsterAbilitySelectorTests|FullyQualifiedName~MonsterControllerTests|FullyQualifiedName~MonsterEncounterTimelineTests|FullyQualifiedName~AreaAiSchedulerTests|FullyQualifiedName~IntentExecutorTests|FullyQualifiedName~MonsterIntentQueueTests|FullyQualifiedName~MonsterAiDebugTests|FullyQualifiedName~BossKitsTests|FullyQualifiedName~MonsterKitsTests|FullyQualifiedName~CampaignActs6To10ParityTests|FullyQualifiedName~AtlasBossDriveTests"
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
- `PerfBench planner` remains ~0.75 ms with the flag on;
- `live.ps1 -Only Gateway` restarts the Gateway with new env; the client may
  drop or exit, then use `live.ps1 -ClientOnly` (default client) to reopen it.

`client_control.py` expects `frida.RPCException`, which frida 17.9.1 exposes
only as `frida.core.RPCException`. If the bridge fails with
`module 'frida' has no attribute 'RPCException'`, run it through a tiny wrapper:

```python
import runpy, sys
sys.path.insert(0, r"<repo>\scripts\dev")
import frida, frida.core
if not hasattr(frida, "RPCException"):
    frida.RPCException = frida.core.RPCException
sys.argv = ["client_control.py"] + sys.argv[1:]
runpy.run_path(r"<repo>\scripts\dev\client_control.py", run_name="__main__")
```

Do not build, run `PerfBench`, or start `dotnet test` while a live soak is
running: the live Gateway hot-reloads the module DLLs, which clears the
`RuleTable`s (scheduler, executor, runtime) and resets the evidence. Start the
stack after the last build.

For a high-coverage soak, mix melee and ranged bodies and churn the population:
every few minutes `/kill all` (death path) or `/despawn all` (removal path),
then spawn a fresh wave (`/spawn_mob ZombieBite@1 normal`,
`/spawn_mob SandSpitter@1 normal`). That exercises registration, death,
unregister, executor cancellation, and re-registration far more often than an
idle crowd.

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

Stage 9 is done for the Core API. Stage 10 (`11-cleanup-validation.md`) is the
only stage where deleting the legacy path is allowed:

1. Remove `Game_AI_NEXT`/`Game_AI_LOD` branches and the old per-player
   `AreaAis`/legacy planner path; keep obsolete public wrappers one release if
   a mod can use them.
2. Keep the permanent regressions (`MonsterAi_Melee_Contact_And_Recovery`,
   lockstep/predictive parity) and the Stage 9 debug/replay tests; delete only
   temporary characterization tests that the permanent ones replace.
3. Run Data, Core, and Gateway suites, `PerfBench planner`/`busy`, and a live
   client pass; verify hot reload and an old compiled mod.
4. Run the deferred formal one-hour soak on the final build.
5. Open the `gm-commands` `/ai` (or `/ai_debug`) PR in LocalExile-Mods after
   `feat/maven-beams` settles; it extends the existing `/ai` name rather than
   competing with it.
6. Update `Agents/status/`, `Agents/roadmap/`, and prepare the PR with the
   required checklist.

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
9113e77af fix(monster-ai): guard executor task bookkeeping (stage 9)
a62d4051d test(monster-ai): cover snapshot trace and stale-swing replay (stage 9)
45f11cb72 feat(monster-ai): add AI snapshot and trace API (stage 9)
d6349e7b3 test(monster-ai): cover the path request budget (stage 8)
44698a24e feat(monster-ai): budget AI path requests (stage 8)
6d5a9324c test(monster-ai): cover the AI tick budget (stage 8)
db98473b7 feat(monster-ai): budget the area AI tick (stage 8)
e8620ab79 test(monster-ai): cover LOD think intervals and wake (stage 8)
3c57ed42b feat(monster-ai): add simulation LOD think intervals (stage 8)
7687cecd7 perf(monster-ai): extend busy for LOD measurement (stage 8)
8bbbcca37 test(monster-ai): cover the area think gate (stage 7)
49b14717d refactor(monster-ai): cache the area think gate lookup (stage 7)
1475e0bc6 refactor(monster-ai): run area AI on an area-owned pass (stage 7)
3207369a4 refactor(monster-ai): extract per-player AI pass frame (stage 7)
6789da009 docs(refactor): refresh lossless context snapshot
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
