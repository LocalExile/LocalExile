# Actor runtime refactor

Status: done (2026-12-04). Scripted encounters no longer add per-player `AreaTick` rows, per-fight
`Gate`s or static fight stores. The area runs one encounter pass per frame, binds the viewers an
encounter asks for, then steps each live encounter once. Authored boss behavior is unchanged.

## Shape

```text
AreaFrames (one driver per area)
  +-- AreaPhase.Ai
        +-- AreaAiScheduler        one think clock per area
        +-- AreaMonsterAiNext      one ordinary AI pass per area
        +-- AreaEncounterHost      one encounter pass per area
              +-- registry[(Area, Name)] -> factory
              +-- live[(instance, Name)] -> IEncounter
              +-- Bind(viewer) for every active viewer, when the encounter needs it
              +-- Step(runner, now) once

IntentExecutor (one per area) -> one active action per body
EncounterContext: Area | Instance | Rng | Output | Formulas | Combat
```

- `AreaEncounterHost` is registered as an `AreaPhase.Ai` system after the ordinary AI pass. It runs
  through `AsPlayer`, so sends and waits see the runner's frame values.
- `EncounterPass` stores the running task. A pass that is still running makes the next frame skip;
  a fault is observed and logged by the pass, never left unobserved.
- `EncounterRegistration(Area, Name, Factory)` is the registry row. A repeat registration replaces
  the factory in place and keeps its position. `EncounterRegistration.AllAreas` (`"*"`) runs after an
  area's exact rows; the Atlas family uses it.
- `IEncounter` is `NeedsBind`, `Bind(viewer)`, `Step(runner, now)`, `Leaving(player)`, `Stop()`.
- `EncounterContext` is created with the live object and carries stable services only. It never
  captures a pass's runner or time.
- `BossEncounter` is a thin optional base for authored fights that share phase/timeline plumbing; it
  is not a second runtime.
- Act 6-10 families register exact-area rows. The Atlas wildcard covers map and pinnacle arenas.
  `GameModule.Load` owns `CleanupEncounters` and the single `EncounterLeaving` player-leaving route.

## Invariants

- One area pass, one scheduler and one executor per area.
- Every active viewer of an encounter that needs a bind is `Bind`-ed before the single `Step`.
- One live encounter per `(area instance, registration name)`; a reload starts a new object.
- The live registry is a `ConcurrentDictionary`; module cleanup snapshots and stops every live object, then clears it.
- No per-player `AreaTick`, no per-fight `Gate` and no static fight store for a migrated family.
- No unobserved fire-and-forget fight start: the encounter pass and executor store their current task; the King
  host observes its fight and rejects a duplicate start.
- One action per body: `Started == Completed + Cancelled + Active`.
- `LifePhaseGate` remains the transition authority; a phase model mirrors it, never advances it.
- Authored behavior stays in its class; the runtime changes ownership, not rotation or packets.
- `SpawnedMonster` stays the actor. No ECS and no universal `Entity`.
- New mobs stay data-first (`MonsterKit`/`MonsterKitHooks`); a code-only mob uses a small controller
  hook, not the encounter lifecycle. `IEncounter` is for multi-actor authored fights.
- AI timing is one area mode: `Base` (default) keeps the legacy step cadence with no plan/path caps;
  `Budgeted` opts into LOD, the 4 ms planning cap and 32 paths/frame. `aiTimingMode` is read once
  when the module loads; each area snapshots it when its runtime is created. A running area keeps that snapshot, but a
  module reload creates a new runtime and may apply the new setting. The cadence
  object is per area, but Base keys `NextChase`/`LastChase` by the acting player (S23), so a co-op
  target handoff gets a fresh Base chase deadline; Budgeted keeps one area-wide clock.
- No published `Game` signature breaks: `KnockbackCommitLocked` is the original three-argument method again, and the
  area-aware overload is internal. `mod-compat` resolves the 8 currently published mods with 0 missing; the campaign encounter hook
  classes are internal `IEncounter` objects no published mod uses, and new diagnostics (`MonsterAiSnapshot`,
  `MonsterAiTrace`) are additive. `PathRequestQueue`, `MonsterAiCadence.Paths` and `KingInMists.CleanupOnUnload`
  are internal.
- Exact-area rows run before `AllAreas` rows, so packet order is unchanged.
- Kill hooks only report to the live encounter; the host's next `Step` applies the change.
- On unload, `StopEncounters`/`CleanupEncounters` stop every live encounter before `RuleTables.Empty`.

## Exceptions

- **King in the Mists** keeps its `FightHost`: the authored fight is a long-lived task with
  `AreaDelay`, maze, ritual and form changes, not a per-frame `Step`. `FightHost` keeps one active fight per
  actor id, rejects a duplicate live start while the first run launches, observes it, and cancels/clears it on
  unload. The captured player remains the owner, so the fight still ends when that player leaves.
- **Sirus in his home arena** keeps the static `Sirus.Fight` with its own `AreaTick`, `Gate` and
  instance store: its intro, storm, phase and packet sequence are a large state machine.
  `SirusFight` covers the Gauntlet/Standalone/Mirage varieties; `AtlasBossController.Matches` excludes
  all Sirus actors.
- **Hybrid campaign bosses** stay on their existing paths: Dominus, Malachai, Izaro, Piety,
  Innocence, Daresso/Kaom, Solaris/Lunaris, Yugul, Kitava Act 5/10, EarlyAct and the Settlers bosses.
  They need an ownership audit before a generic host can claim them. The remaining `AreaTick` rows
  are these hybrids, framework or league work.

## Tests and evidence

- Runtime invariant suite (local, not committed): the scheduler, pass, executor, targeting, ability-selection
  and encounter-host tests (112 cases) live on the fork branch `refactor/actor-runtime-tests` (`ef04982ee`).
  Since #1956 makes `tests/` maintainer-only, the suite is run locally against the Gateway project's Game
  reference and is not part of this PR. It covers the pass guard, bind-before-step, register/replace in place,
  one live object across passes, stop/clear, and the executor/encounter invariants.
- Suite conventions (kept with the branch): `Trait("contract", "runtime")` marks an invariant that must survive
  boss re-authoring; `authored-content` is a player-visible boss baseline, updated with the content; `parity` is
  temporary copied-oracle evidence with a retirement condition; `known-gap` records a documented residual.
- Full suites on the pre-trim integration head `b677a8e0e` (merge `5d9853106`): Release build; Data 47/47;
  Core 568/568; Gateway **1532 passed, 1 skipped, 0 failed** (1533), including the runtime suite. After #1956
  trims Gateway.Tests to framework invariants, the post-merge head `fe08306a6` (merge `0efe63071`) passes
  Data 47/47, Core 568/568 and Gateway **18 passed, 1 skipped** (19); `mod-compat` 8 published mods, 0 missing
  (upstream removed the old `pob-1.0.5` asset).
- `PerfBench boss` (The Shaper, `MapWorldsShapersRealm`, seed 1, fixed adds; 75% intermission warmed,
  50% measured): host pass **0.022 ms average / 0.876 ms peak**, area frame 0.476/1.651 ms against
  the 4 ms per-area-frame budget; executor invariant `ok`; phases 2. `PerfBench busy` **132.629
  ms/game second** (an earlier same-machine upstream run: 196.778). `PerfBench planner` **793.44 µs/step
  and 80.088 KB/step** against upstream `c23dcebab` alone at 881.195 µs/step and 80.109 KB/step, in
  the shared machine's ±20% band. An earlier merge port built the stealth notice range for every
  monster, aggroed or not (262.5 KB/step); it is now built only when a hostile monster has not noticed
  the player yet and is inside the raw notice range.
- Live co-op: Gruthkul before/after the 50% enrage and a Shaper 75% intermission in a shared campaign
  instance sent the same cast packet hex to both connections, with one controller/fight start.
- Pause: with Gruthkul mid-rotation, the paused interval sent no `[Gruthkul]` cast; the next cast
  followed the resume. `pause` is now a client-bridge command (`C→S 0x1d4`).
- Ordinary AI: `/ai off` froze the crowd's positions for the checked interval; `/ai on` was accepted.
  Gemling's deferred kill hook: `/kill near 50` produced `3 fallen -> 4 survivors healed -> Tier 2`
  and the Tier 2 casts, so the host applied the deaths on its next step.
- Review fixes (2026-12-06, head after the review): a rejected `IntentExecutor.Start` completes the planned
  swing, and every interrupt of an executor-owned action (stun, ordinary knockback, Rampage's `AlwaysStun`, sleep,
  leash, target change, Conversion Trap end and a travel landing) releases the executor and the cadence marker;
  `KnockbackCommitLocked` keeps its public three-argument signature and the area-aware overload is
  internal; decoy/taunt ownership is a tri-state, and a grace-period taunter is ignored before the foreign-owner
  reject; the nearest rule uses the base notice/leash ranges, so the 2,285 varieties with MinAgroRange below
  MaxAgroRange keep the base chase distance; a chase spends the path budget and its retry deadline only when it
  repaths; a budget/pass deferral returns the brain to the next frame; executor and King work run outside their
  locks, `FightHost` admits by an `Active` entry so a duplicate start cannot enter while the first run is still
  launching, and `IntentExecutor.Run` observes faults; `Leaving` drops the per-player encounter entries, including
  `Act6To8SideBossPolish`'s magma exposure; the encounter host creates one context per live object and allocates
  its scan list and viewers only when a boss is found; `Monsters.cs` UTF-8 is restored.
- Second review round (2026-12-07, integration bases `d63695dbc` and `5d9853106`): `StepRows` skips the
  viewer scan and `Bind` for an encounter whose `NeedsBind` is false (the Atlas family), the live registry is
  a `ConcurrentDictionary` that module cleanup snapshots before clearing, and `AbberathEncounter.Fight` drops
  its unused `JumpOutMarkers` accessor. The second merge resolves the `Monsters.cs` conflict by keeping the
  one-pass architecture and ports upstream's bandit-camp hold and Merveil intro hold into `MonsterAiPass`
  and `MonsterPlanPhases`. No packet, rotation or authored-boss behavior change.
- Parity pass (2026-12-06, after the architecture audit): `AiTimingMode` defaults to `Base` and
  `Budgeted` is opt-in; `PathRequestQueue`/`MonsterAiCadence.Paths`/`KingInMists.CleanupOnUnload` are
  internal; SideBoss selects the giant trigger from the event that saw all aberrations dead at report
  time, Gemling applies each reported death separately (scan deaths stay one batch), and
  `EncounterLeaving`/`StopEncounters` isolate a throwing encounter so the rest still clean up. The
  2026-12-07 live run confirmed the exact chance-on-hit knockback, an isolated Rampage cancel and the
  135-cell leash; the concurrent duplicate-start race remains `not-reproduced` because the live stack
  has one host, and is covered by the suite's concurrency test (kept on the tests branch).
- In-process differential (2026-12-07, base `d8f9073fc` vs head `6a2927b98`, one runner built in each
  worktree, two runs per side): S01-S09, S11, S13 and S14 produced byte-identical normalized traces, so the
  `Monsters.cs` `PlanMonsterAi` -> `MonsterAiPass`/`MonsterPlanPhases` hunk keeps phase/order/state behavior.
  S23 first found an area-wide cadence residual; Base now keys the chase clock per acting player and the
  re-run is byte-identical to base, while Budgeted keeps the area clock. The suite's S23 test drives the real
  `PlanMonsterAi` path with a Base cadence across a co-op handoff, so dropping the acting player from the cadence
  call sites fails the suite. S15-S17/S20-S22 are head-only invariants (host, PhaseController, King host, leaving
  route, intents); S18/S19 (Abberath/Shaper) remain `not-reproduced`; map-realm co-op is confirmed
  live through the hideout/map-device path (first-bind bar caveat below). Full report:
  `artifacts/pr-1914/parity/evidence/03-in-process/03-report.md` (local, not committed).
- Review-fix verification: build 0 warnings/0 errors; Data 47/47; Core 568/568; the pre-trim Gateway suite ran
  locally from the tests branch (1532 passed, 1 skipped), including regression cases for the production
  knockback/Rampage/stun executor wiring, the King concurrent-start race, the grace taunt, the Act 6-8
  `Leaving` key, the base MinAgroRange targeting, SideBoss/Gemling kill semantics, both AI timing modes,
  encounter leaving/stop isolation and the Atlas per-viewer boss bar. The unused test-only `MonsterBrain`
  action lifecycle was removed; its state/target mirror remains. `mod-compat`
  checks the 8 currently published mods with 0 missing; upstream removed the old `pob-1.0.5` asset. `PerfBench boss`
  on the Base default:
  host pass **0.022-0.026 ms average / 0.631-1.184 ms peak**; `planner` **730.649-735.971 us/step and
  80.088 KB/step**; `busy` **157.680 / 170.169 / 198.433 ms per game second** (median 170.169) in three runs on
  a shared machine.
  The previous `Budgeted` opt-in measured **0.021-0.024 ms / 0.52-0.725 ms** host, **681.948-708.545 us/step**,
  and **102.999 / 132.672 / 145.162 ms/s** (median 132.672). Neither busy range has a same-run upstream
  baseline and both spreads are wider than the +/-20% band, so they are ranges, not regression/improvement claims.
- Review-fix live runs (2026-12-06, Nullifier clients with lazy buffers off): the first run (head `b6df8cfd7`)
  reproduced ordinary combat and ownership (`invariant=ok`), Leap Slam knockback (nine shoves, no wedge), a
  Rampage tier-15 stun nova, a Primeval Watcher notice at about 16 cells but not at about 35, one King fight start
  and a `Game` hot reload without a duplicate, Gruthkul casts and area re-entry. The second run (head `cc5b4d6b9`)
  put two clients in one `1_1_2` instance: a real Enduring Cry taunt with the owner in grace did not hold the
  monster (it targeted the other player), and with grace off the same taunt targeted the owner. The grace was set
  by a temporary test mod after the cast because casting ends entry grace; the targeting code was unchanged. The
  2026-12-07 run (head `7201682a9`, N11Witch in `1_1_2`) confirmed the exact chance-on-hit knockback via the
  native `0x1af` (no `0x0f8`), an isolated Rampage tier-15 cancel (`cancelled` +1) and the 135-cell leash
  (chasing at 133.1, returning home at 144.1). The concurrent duplicate-start race remains `not-reproduced`
  because the live stack has one host; the committed concurrency test covers it. Both runs restored the
  database, stopped their processes and left `git status` clean.
- Post-parity live smoke (head `a194079c8`, `-PortBase 25200`, Nullifier): Gruthkul controller/casts ran
  without errors; Abberath sent the jump-out marker `0x02bb` Creates before the `DoorAbberathPhase1/2`
  Creates (`21:06:15.778`), restoring the base order; Vilenta's controller ran without errors, but its
  current layout had no door placements, so the gate-create check was `not-reproduced`. `invariant=ok`,
  no `intent action failed`/`encounter pass failed`/`fight failed`; database restored.
- Final base-timing/kill-hook smoke (head `0bba80982`, `-PortBase 25300`, Nullifier): settings default is
  `base`; `Game_TRACE=ai` showed `planned` growing by ~19-20 per frame, `budgetHits=0`, `hostSkipped=0`,
  `invariant=ok`; five Lingering Aberrations killed -> one Towering Aberration at `(564,951)` (the last
  listed kill, no duplicate); two Gemling deaths in one frame produced two `GemlingRestoreLife`/tier
  triggers, not one batch; Gruthkul controller and casts and area re-entry were error-free.
- Atlas boss-bar recheck (head `3547c9d56`, `-PortBase 25500`, three Nullifier viewers): one fight start and
  exactly one `0x02bc boss_life_bar 1` per connection; a late third viewer received only its own bar; the
  creator left and re-entered and received its new connection's bar with no repeat for the others and no
  second fight start. `invariant=ok`, no host/fight/intent failures. The earlier map-realm path was
  `not-reproduced` because party travel to a map member is refused; the `1_1_2` spawned-Shaper fallback
  covered first bind, late join and re-entry. The 2026-12-07 run below replaced it with the hideout/map-device
  path.
- Map-realm co-op live (2026-12-07, head `7201682a9`, `-PortBase 23000`, two normal session clients): the guest
  visited `testtest`'s `HideoutForest` with C→S `0x17a`; both `0x001d` lines show `InstanceId = 1`,
  `AreaHash = 65379`. The owner activated `MapWorldsShapersRealm` (`0x00d8`, `0x3c88`, six portals); the owner
  took portal place 0 into a new instance and the guest place 1 into instance 3; both `0x001d` lines show
  `InstanceId = 3`, `AreaHash = 15496`, seed `373243937`. Exactly one Shaper `fight started`, and exactly two
  viewer-scoped `0x02bc boss_life_bar 1` lines (one per connection, identical bytes
  `02BC0800000100000000000000090B0300010200000000`). Caveat: the natural first `Bind` sent no bar because the
  Shaper was created asleep; the bars were captured after waking/moving him and re-entering the same instance.
  That is the known asleep-bind ordering issue, not per-viewer duplication. Setup note: the disposable DB copy
  seeded `testtest`'s hideout profile; the unlock path itself was not counted as evidence. Production DBs were
  untouched; integrity `ok`.
- Re-verified on the review-fix head (2026-12-06, DirectX 11 session; the `-Nullifier` path did not
  start on this client build): Gruthkul `2_7_9` controller active, Upheaval/Despair Wave/Earthquake casts,
  and the sub-50% enrage after damage; Abberath `2_6_8` phase 1 controller and Meteor Upheaval casts; the
  Shaper `MapWorldsShapersRealm` fight started and ran its own steps; the King `AzmeriLeagueBoss` fight was
  active with its approach blinks/strafes; a `Game` module hot reload unloaded/loaded while the client
  stayed in the area; `Game_TRACE=ai` reported `host=... invariant=ok` with `rejected=0`/`cancelled=0`;
  `pause` (C→S 0x01d4) answered 0x01d3 paused/resumed, and `/ai off`/`/ai on` were accepted (the spawned
  test monster stood still in both states, so the freeze itself was not proven). Co-op `1_1_2` with two
  Null-renderer clients (`Game_NULLIFIER_ARGS=--lazy-null-buffers 0`): party formed, party travel put both
  in the same instance, the Shaper fight started, and both connections received the same `0x02bc
  boss_life_bar 1` bytes. Co-op Decoy/Enduring Cry on that instance: a second player standing 3-5 cells
  away and attacking did not steal the monster from the owner's Decoy Totem or Enduring Cry; a temporary
  probe (reverted) logged `Reject` for the non-owner's selector pass and `Accept` for the owner's, matching
  the selector tests.
- Known limitations: the King's captured-player owner; private arenas do not share a `/goto` party
  instance; the Vastiri mummy `Use` wave was not repeated; the one-hit King run skipped the
  92/73/55 rituals.
- Pre-existing issues found live, not caused by this refactor: `Act6To8Driver.CastAction` orders a
  zero-length walk, so a boss can look like it runs in place while casting; and a boss bar may not
  replay after a portal re-entry when the area-level `BossBars` already contains the id and the boss
  was asleep at the join. Both are separate fixes.

## Rollback

Revert by ownership layer: the contract/host, the King, the Act 6-10 families, Atlas, the Gruthkul
model. Each layer is independently revertible and leaves the game playable; keep the ownership
commits separate while a layered rollback is still possible.

## Follow-ups

- Give the King a long-running encounter contract, or split its loop into `Step` without changing
  the authored script.
- Move Sirus's home fight onto `IEncounter` and prove intro, phases, storm and death live.
- Audit and migrate the hybrid bosses one family at a time.
- Re-run the Act 6-10 co-op rows with joins before and after their first phase; use the map
  device/portal path for private arenas.
- Fix the `CastAction` zero-length walk so a boss stops without a run animation, and prove it on the
  Act 6-10 controllers.
- Fix the boss-bar replay after a portal re-entry (per-player `BossBars`, or re-send once the boss is
  awake), and prove it on Abberath phase 2.
- Optional: split `Modules/Core/Game/Monster/` into subject folders after this refactor lands.

## References

- `Modules/Core/Game/Monster/AreaEncounterHost.cs` - host, pass, registry and live store.
- `Modules/Core/Game/Monster/EncounterContract.cs` - `IEncounter`, context and registration.
- `Modules/Core/Game/Monster/MonsterAiSystem.cs` - scheduler, ordinary AI pass and executor binding.
- `Modules/Core/Game/Monster/IntentExecutor.cs` - one active action per body.
- `Modules/Core/Game/Monster/MonsterControllers.cs` - scripted-variety registry and hooks.
- `Modules/Core/Game/Monster/AtlasBosses.cs` - `AtlasEncounters` and the Atlas wildcard.
- `Modules/Core/Game/Monster/KingInMists.cs` - `FightHost` and the long-lived fight.
- `Modules/Core/Game/Monster/Sirus.cs` - the static home fight.
- [Agents/status/monsters.md](../../status/monsters.md) - the project status lines.
- [dev/performance.md](../dev/performance.md) - the `boss` PerfBench scene and hot-path rules.
- [dev/live-testing.md](../dev/live-testing.md) - the real-client recipe.
- [dev/review-checklist.md](../dev/review-checklist.md) - the co-op/lifecycle gate.
