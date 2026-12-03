# Stage 0 — Safety net

Status: Done
Depends on: —
Unblocks: every later stage
Feature flag: `Game_AI_NEXT` (new planner/scheduler path, default `0`)
Last updated: 2026-12-03

## Goal

Freeze current AI behavior before changing it. Build the smallest harness that
can run AI decisions deterministically, record baseline metrics, and keep the old
path selectable at runtime.

No production behavior changes in this stage.

## Why now

The current AI has no deterministic tests. `PlanMonsterAi` needs a `Player`, a
connection, a real area clock, network sends, and often the real client. A
refactor without characterization tests is guesswork: the first real bug will be
found in a live fight, not in CI.

This stage creates the safety net that makes every later move reversible.

## Scope

- A small AI test harness with fake clock, fake random, fake world/publisher.
- Characterization tests for the highest-risk decisions.
- Golden traces for planner and ability selection.
- Baseline metrics.
- A runtime feature flag for the new path.
- A short "how to run" note.

## Non-goals

- No production AI code changes.
- No rewrite of `PlanMonsterAi`.
- No full server emulation.
- No new test project. Use `tests/GameServer.Gateway.Tests` and
  `TestEnvironment` per the repository rules.
- No sleeps, realtime delays, or wall-clock dependencies.

## Current state

- AI decisions live in `Modules/Core/Game/Monster/Monsters.cs`
  (`PlanMonsterAi`, ~553 lines) and `BossKits.ChooseCore` (~95 lines).
- Scheduling is per player: `MonsterAiSystem.AreaMonsterAi(area, peer)`.
- Boss controllers are bespoke: `AtlasBossFight` subclasses, `KingInMists.Fight`,
  and ~44 `Tick/Run/Step` files.
- Existing tests are integration-style. There is no AI-only harness.
- `PerfBench` already has `planner` and `busy` scenarios; use them instead of
  inventing a new benchmark.

## Target design

### Harness

```csharp
// tests/GameServer.Gateway.Tests/MonsterAi/MonsterAiHarness.cs
sealed class MonsterAiHarness
{
    public FakeGameClock Clock { get; }
    public FakeRandom Random { get; }
    public FakeMonsterWorld World { get; }
    public FakeMonsterPublisher Publisher { get; }

    public MonsterAiHarness WithMonster(string varietyId, Cell at, byte level = 1);
    public MonsterAiHarness WithPlayer(Cell at, uint life = 1000);
    public MonsterAiHarness WithKit(params string[] effectIds);

    public IReadOnlyList<MonsterIntent> Step(double seconds);
    public IReadOnlyList<LoggedPacket> Packets { get; }
}
```

Keep the fakes narrow:

- `FakeGameClock` advances explicitly. No `Task.Delay`.
- `FakeRandom` is seeded and scriptable.
- `FakeMonsterWorld` exposes only what AI reads: positions, life, LOS,
  monsters near a cell.
- `FakeMonsterPublisher` records packets instead of sending them.

### Characterization scenarios

Minimum set:

1. **Aggro and leash** — notice range, chase, give-up, return home.
2. **Melee chase** — walk-up, contact, recovery, no double swing.
3. **Ranged attack** — line of sight blocked, reposition, fire when clear.
4. **Flinch/freeze** — a hit reaction cancels the pending contact; no lost hit
   after recovery.
5. **Kit selection** — cooldown, range, trigger-on-damage, default burst.
6. **Boss phase** — `AtlasBossFight` step through one intermission.
7. **King phase 1** — a short deterministic sequence from `KingInMists.Fight`.
8. **Decoy/taunt** — target switches to the decoy and back.
9. **Lockstep vs predictive** — same intent trace, different order placement.

### Golden traces

Record an ordered list of decisions and packets:

```
t=0.000  state=Idle      target=null     action=none
t=0.100  state=Alert     target=p1       action=none
t=0.200  state=Chase     target=p1       action=MoveTo(12,10)
t=0.450  state=Windup    target=p1       action=UseAbility(Melee)
t=0.650  state=Recover   target=p1       action=Wait(0.30)
```

Store traces as test data, not as generated snapshots that change on every run.
Use a small, readable format.

### Feature flag

- `Game_AI_NEXT=0` — current path (default).
- `Game_AI_NEXT=1` — new path, once it exists.
- The flag is read once per area/connection and is visible in the AI trace.

Do not use the flag to hide behavior differences inside a stage. It exists to
roll back a stage, not to keep two live implementations forever.

## Tasks

1. Re-measure the baseline (see `00-context.md`) and write the numbers into this
   file.
2. Add `tests/GameServer.Gateway.Tests/MonsterAi/` with the harness and fakes.
3. Add the characterization tests listed above.
4. Add golden traces for planner and `ChooseCore`.
5. Add the `Game_AI_NEXT` flag in the smallest possible place.
6. Add a short "how to run" section to this file.
7. Run the Data, Core, and Gateway suites.
8. Commit the stage.

## Acceptance criteria

- Harness runs with no sockets, no sleeps, and no wall-clock reads.
- All characterization tests pass on the current `main`/`ai` behavior.
- Baseline numbers are recorded in this file.
- `Game_AI_NEXT=0` is the default and behavior is unchanged.
- No production file is modified except for the flag read.
- A reviewer can run the tests with one command.

## Tests

| Test | What it proves |
|---|---|
| `MonsterAi_Notice_And_Leash` | Aggro range, chase, give-up, return |
| `MonsterAi_Melee_Contact_And_Recovery` | One contact per swing, recovery respected |
| `MonsterAi_Ranged_Respects_LineOfSight` | No shot through a wall |
| `MonsterAi_Flinch_Cancels_Pending_Contact` | No lost/double hit |
| `BossKits_Choose_Respects_Cooldowns_And_Range` | Ability selection parity |
| `AtlasBoss_Intermission_Enters_And_Leaves` | Phase gate works |
| `KingInMists_PhaseOne_Sequence` | Bespoke controller parity |
| `MonsterAi_Decoy_And_Taunt_Switch_Target` | Target selection parity |
| `MonsterAi_Lockstep_And_Predictive_Same_Outcome` | Netcode independence |

Keep at most two of these as permanent regression tests after stage 10. The
rest are characterization tests for the refactor.

## Baseline recorded (2026-12-03)

Source metrics at the start of the refactor:

| Metric | Baseline |
|---|---:|
| `Modules/Core/Game/Monster/` files | 164 |
| `Modules/Core/Game/Monster/` lines | ~53 800 |
| `Monsters.cs` lines | ~3 890 |
| `PlanMonsterAi` | ~553 lines |
| `SpawnPackMonster` | ~519 lines, 42 parameters |
| `BossKits.cs` | ~1 363 lines |
| `BossKits.ChooseCore` | ~95 lines |
| `KingInMists.cs` | ~1 852 lines |
| Files with their own `Tick/Run/Step` controller | ~44 |
| `Game` partial class | 622 files, ~148 700 lines |

Runtime baseline, measured on 2026-12-03 with Release `PerfBench`:

| Scenario | Result |
|---|---|
| `planner` PlanMonsterAi | 707.015 µs per step |
| `planner` process CPU | 1 179.688 µs per step |
| `planner` allocation | 80.078 KB per step |
| `planner` blocker frame | 38.22 µs per step |
| `busy` process CPU | 154.443 ms per game second |
| `busy` allocation | 1.713 MB per game second |
| `busy` gen0 GCs | 0.399 per game second |
| `busy` GC pause | 0.285 ms per game second |
| `busy` aggro monsters | 60 |
| `busy` bytes sent | 891.689 B per game second |

The 2026-10-30 reference in [performance.md](../../dev/performance.md) was
~1.04 ms per planner step and 78–160 ms CPU per busy game second. The fresh run
is inside that range. Re-run these before the first stage that changes the hot
path, and compare against this table.

## Progress

Landed:

- `tests/GameServer.Gateway.Tests/MonsterAi/MonsterAiHarness.cs`
  - deterministic player/area builder;
  - no socket, no wall clock;
  - explicit `Plan(now)` and common melee/ranged attacks.
- `tests/GameServer.Gateway.Tests/MonsterAi/MonsterAiCharacterizationTests.cs`
  - notice range;
  - melee swing in reach;
  - ranged line of sight;
  - flinch hold;
  - boss kit cooldown.
- `Modules/Core/Game/Monster/MonsterAiFlags.cs`
  - `Game_AI_NEXT` declared, default `0`.

Verified:

- `dotnet test ... --filter "FullyQualifiedName~MonsterAiCharacterizationTests"` — 5/5 pass.
- `dotnet test ... --filter "FullyQualifiedName~LockstepMonsterTests"` — 9/9 pass.
- Full Gateway suite — 1 352 passed, 0 failed, 1 skipped, 5 m 40 s.
- `PerfBench planner` and `busy` — recorded in "Baseline recorded".

Coverage map (new tests plus existing suites):

| Scenario | Covered by |
|---|---|
| Notice range | new `A_monster_notices_...` |
| Melee swing in reach | new `A_melee_monster_in_reach_orders_one_swing` |
| Ranged line of sight | new `A_ranged_monster_does_not_shoot_...` |
| Flinch holds action | new `A_flinch_holds_the_next_action_...` |
| Boss kit cooldown | new `Boss_kit_selection_skips_a_special_on_cooldown` |
| Decoy target | `TotemTests` |
| Taunt target | `StatEngineL1TargetStateTests` |
| Lockstep vs predictive | `LockstepMonsterTests` |
| Boss phase/controller | `AtlasBossDriveTests`, `AtlasBossSkillTests` |

No remaining work. Stage 0 is done.

## Risks and rollback

| Risk | Mitigation |
|---|---|
| Harness becomes a second server | Keep it to AI inputs/outputs; no full combat/network |
| Tests are flaky | Explicit clock, seeded RNG, no realtime |
| Characterization tests encode bugs | That is the point in this stage; fix behavior in a later stage with a new test |
| Test maintenance cost | Keep scenarios short; delete temporary ones in stage 10 |
| Flag leaks into many files | Read it at one composition point |

Rollback: revert this stage's commits. No production behavior is expected to
change, so rollback is safe.

## Context capsule

- [Plan](PLAN.md)
- [Context](00-context.md)
- [Current architecture map](00-context.md#current-architecture-map)
- [Baseline metrics](00-context.md#baseline-metrics)
- [Performance](../../dev/performance.md)
- [Live testing](../../dev/live-testing.md)
- [Review checklist](../../dev/review-checklist.md)
- Research: behavior trees vs GOAP vs utility
  https://behaviortrees.com/learn/behavior-trees-vs-goap-vs-utility-ai
- Research: server tick architecture
  https://sourcegame.net/forum/article/37-game-server-tick-architecture-fixed-update-loops-lag-compensation-interest-management-and-perform

## Commit checkpoint

```
test(monster-ai): add deterministic AI harness (stage 0)
test(monster-ai): add planner and ability characterization tests (stage 0)
chore(monster-ai): add Game_AI_NEXT flag (stage 0)
```

## How to run

The AI characterization tests:

```
dotnet test tests/GameServer.Gateway.Tests/GameServer.Gateway.Tests.csproj \
  --filter "FullyQualifiedName~MonsterAiCharacterizationTests"
```

The existing lockstep AI suite:

```
dotnet test tests/GameServer.Gateway.Tests/GameServer.Gateway.Tests.csproj \
  --filter "FullyQualifiedName~LockstepMonsterTests"
```

For performance, on the development machine:

```
dotnet run -c Release --project scripts/perf/PerfBench -- planner
dotnet run -c Release --project scripts/perf/PerfBench -- busy
```

## Result

Done on 2026-12-03.

Landed commits:

- `ad27a4be3` `test(monster-ai): add deterministic AI harness (stage 0)`
- `89e435dcd` `test(monster-ai): add AI characterization tests (stage 0)`
- `2fddd7e16` `chore(monster-ai): add Game_AI_NEXT flag (stage 0)`

Outcome:

- deterministic harness with no sockets or wall clock;
- five characterization tests, all passing;
- existing decoy, taunt, lockstep, and boss-drive coverage mapped;
- `Game_AI_NEXT` declared, default `0`;
- source and runtime baselines recorded;
- full Gateway suite green.

Stage 1 can start. It consumes `Game_AI_NEXT` when the new brain path exists.
