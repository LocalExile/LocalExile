# Monster AI refactor

Status: done (2026-12-04). The legacy per-player path and the temporary
`Game_AI_NEXT`/`Game_AI_LOD` flags are gone. The AI now runs as one area-owned
pipeline: perception and targeting -> planner phases -> intents -> executor.

## Shape

- `AreaAiScheduler` (one per `GameArea`) is the think clock: a version-guarded
  priority queue by `NextThinkAt`, body registration, and dead/removed cleanup.
  `MonsterAiThink` sets the interval: engaged monsters keep the per-frame step;
  idle monsters think slower with distance.
- `AreaMonsterAiNext` is the one serialized area pass. It plans the due brains
  for the player each monster acts for, in the players' join order.
- `MonsterAiPass.Frame` is the per-player phase chain. Candidates remain the
  player's nearby monsters in the old order, so surround slots and packet order
  are preserved.
- `MonsterIntents` and `MonsterOrderPresenter` turn plan lists into intents and
  lockstep-aware orders.
- `IntentExecutor` owns one active action per body: start, contact, complete,
  cancel. A target change cancels ownership once; the swing path has no
  fire-and-forget `_ =`.
- `AiTickBudget` (4 ms per area frame) and `PathRequestQueue` (32 requests per
  frame) defer work to the next think instead of dropping it. Paths stay
  synchronous because lockstep placement needs the result in the same pass.

## Invariants

- One area pass, one scheduler, and one executor per area.
- One action per body; `Started == Completed + Cancelled + Active`.
- `NextThinkAt` belongs to the scheduler; the observation mirror never writes it.
- Only idle monsters get LOD; `Aggro` or any non-`Idle` state keeps the step.
- Wake pulls a deadline forward: player hit, wake-zone entry, pack alert,
  reaggro, and post-target engagement.
- Planning order is player-major. Do not make it monster-major without parity
  for surround slots and packet order.
- The network mode does not change decisions: lockstep placement stays in the
  presenter.

## Debug

- `Game.Snapshot(player, id)` answers state, target and reason
  (decoy/taunt/nearest), phase, current effect, action phase, next think,
  cooldowns, and the next encounter-timeline events.
- `MonsterAiTrace` is an opt-in bounded ring per player/monster. When off it is
  one static read and no allocation; when on it records target, state, and the
  ability choice with its consideration scores.
- `Game_TRACE=ai` prints the ownership line: scheduler/planned, budget, paths,
  executor counters, and `invariant=ok`.
- The `/ai` (or `/ai_debug`) chat command is a `gm-commands` follow-up in
  LocalExile-Mods; the Core query API above is the durable part.

## Tests

Fast set (131 tests):

```powershell
dotnet test tests\GameServer.Gateway.Tests\GameServer.Gateway.Tests.csproj --no-build `
  --filter "FullyQualifiedName~LockstepMonsterTests|FullyQualifiedName~MonsterTargetingTests|FullyQualifiedName~MonsterBrainTests|FullyQualifiedName~MonsterAiPlannerBehaviorTests|FullyQualifiedName~MonsterAiDeterminismTests|FullyQualifiedName~MonsterIntentsTests|FullyQualifiedName~MonsterAbilitySelectorTests|FullyQualifiedName~MonsterAbilitySelectorRuntimeTests|FullyQualifiedName~MonsterControllerTests|FullyQualifiedName~MonsterControllerLegacyParityTests|FullyQualifiedName~MonsterEncounterTimelineTests|FullyQualifiedName~AreaAiSchedulerTests|FullyQualifiedName~IntentExecutorTests|FullyQualifiedName~MonsterAiDebugTests|FullyQualifiedName~BossKitsTests|FullyQualifiedName~MonsterKitsTests|FullyQualifiedName~CampaignActs6To10ParityTests|FullyQualifiedName~AtlasBossDriveTests"
```

Stage gate:

```powershell
dotnet test tests\GameServer.Gateway.Tests\GameServer.Gateway.Tests.csproj --no-build `
  --filter "FullyQualifiedName!~ScarabEncounterTests.Scarab_encounters_use_generated_shrines"
```

Performance:

```powershell
dotnet run -c Release --project scripts/perf/PerfBench -- planner
dotnet run -c Release --project scripts/perf/PerfBench -- busy
```

## Evidence

- Merged base: Data 47/47, Core 568/568, Gateway 1 462 passed, 1 skipped
  (known Scarab flake excluded).
- One-hour flagless soak on the refactor head: `started=39207 completed=39206
  rejected=0 cancelled=0 invariant=ok`; continuous melee and ranged attacks.
- Hot reload: Game unloaded/loaded, counters reset, monsters kept acting.
- `mod-compat`: 9 published mods, 0 missing server references.
- `PerfBench planner` 728 µs/step; `busy` 125.0 ms per game-second.

The AI suite is kept as the refactor's regression suite; the pull request needs
the maintainer's `extra-tests` label.

## Follow-ups

- Asynchronous path workers, once lockstep has a result protocol.
- The `/ai`/`/ai_debug` command in LocalExile-Mods' `gm-commands`.
- Boss migration onto the area encounter host: delivered; see
  [actor-runtime.md](actor-runtime.md).
- A boss-scale `PerfBench` scene (boss, phases, adds): delivered; see
  [actor-runtime.md](actor-runtime.md).

## References

- `Agents/docs/protocol/11-skills.md` — monster actions and contacts.
- `Agents/docs/dev/performance.md` — hot paths and `PerfBench`.
- `Agents/docs/dev/live-testing.md` — the live client.
- `Agents/status/monsters.md` — the one-line project status.
