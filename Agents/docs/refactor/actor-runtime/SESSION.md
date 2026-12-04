# Session state — actor-runtime refactor

Updated: 2026-12-04 (Stages 1-6 delivered; Stage 7 validated on the merged head, ready for review)
Branch: `refactor/actor-runtime-stage-1`; run `git log -1` for the current head.
Local base: `18ec3c584` (planning docs head); integrated `upstream/main` `669e8003d` at head `50d20de7d`;
no PR, no push.
Docs: `Agents/docs/refactor/actor-runtime/` (`PLAN.md`, `00`-`07`, `RESEARCH.md`, this file).

## Resume here after context compression

Open a new chat and read only these, in order:

1. this file (`SESSION.md`);
2. [PLAN.md](PLAN.md) — stage order and status;
3. the one stage being worked on: [07](07-final-validation.md) now (Stage 6 is delivered; its
   [06](06-encounter-contract.md) record is reference);
4. only the code symbols the stage names.

Do **not** paste the old conversation or bulk-read every doc. The durable memory is this file plus
the stage doc; the rest is reference.

Before coding, verify:

```powershell
git status --short          # expect only ?? src/GameServer.Patch/Properties/
git log --oneline -5        # code head 50d20de7d; docs head after it
git branch --show-current   # refactor/actor-runtime-stage-1
```

If a live stack is running, stop it before a build/hot reload. If a suite is running, wait for its
result; do not start a second build.

The first action is **Stage 7**: read [07-final-validation.md](07-final-validation.md). Stage 6 is
delivered (all in-scope families are `IEncounter` objects; the adapter is gone). King stays on its
`FightHost` (recorded exception).

## Stage 7 remaining (exact)

The audit, dead-`Tick` removal, final suites, the perf baseline, the boss perf scene, the live
co-op checks and the `upstream/main` integration are done (numbers below). Only the PR remains, and
the user has not asked for one:

1. **Boss perf scene — done.** `PerfBench boss` is The Shaper in `MapWorldsShapersRealm` (seed 1)
   with 12 fixed adds; the 10 s window opens the 50% intermission after warming the 75% one. Host
   pass average 0.022-0.023 ms, peak 0.61-0.66 ms (4 ms budget); executor invariant ok. The host
   pass keeps `LastMs`/`PeakMs`/`TotalMs` (`EncounterPass`). The Black Star variant peaked at 7.8 ms
   because its intermission spawns two unique clones; that is why the scene uses The Shaper.
2. **Live co-op — done for the named families.** Gruthkul (`2_7_9`): join before the 50% enrage,
   `sub-50% HP enraged!`, second player left and re-entered after it; the same `[Gruthkul] Despair
   Wave`/`Earthquake`/`Upheaval` packet hex reached both; one controller. Atlas: level-1 Shaper in
   the shared campaign instance (`2_7_9`; the private arena `/goto` still gives the second player its
   own instance); the 75% gate clamped life and the bullet-hell hits and the `0x4003` cast reached
   both; one `fight started`. Act 6-10 Stage 4 co-op rows (Abberath, Ralakesh, Dawn, Garukhan,
   Vilenta) stand; King's private-arena and captured-owner limitations stand. Hot reload is the
   Stage 5/6 evidence. `/kill` does not bypass a phased boss; force the phase with `/set_stat` +
   `object:interact`.
3. **Final integration — done.** Fetched `upstream/main` = `669e8003d`, merged it at `50d20de7d`
   (only `GameModule.Load` conflicted: keep both `MonsterHitWakes` and `InstallAscendancyEventRules`).
   Release build ok; Data 47/47, Core 568/568, Gateway **1486 passed, 1 skipped, 0 failed**;
   `mod-compat` 9/0. Perf: planner 818.562 µs/step (728 reference, within ±20%), busy
   187.301/226.368 ms/s (pre-merge refactor head 156.017; delta is upstream/main; the 15 s warm-up
   run is invalid because the crowd kills the player), boss 92.127 ms/s, host avg 0.028 ms / peak
   1.269 ms, executor invariant ok. Live co-op re-run on the merged head: Gruthkul and Shaper 75%
   again shared the same cast hex with one controller/fight start. No PR/push (not asked).

Known limitations to repeat in the final record: the King's captured-player owner (a co-op fight
stops when that player leaves); private-arena `/goto` co-op; the Vastiri mummy `Use` wave run was not
repeated (kept instance had `open=2`); Stage 5's one-hit King run skipped the 92/73/55 rituals; the
Act 6-10 co-op rows are the Stage 4 evidence, not re-run in this pass; the Frida bridge failed after
`/com` commands on the hotfix client (a fresh client works again).

Live command recipe (use `-Release` for the final build; the default Debug host beside a Release
module fails with a `MissingFieldException`): `scripts/dev/live.ps1 -Release -NoClient -NoBuild`,
then `-Release -ClientOnly -Session <name>`, `login:offline` / `localdev1`,
`character:play:GruthkulTest`, `/goto <area>`, `/god immune`, `/mobs`, `/tp x y`; `/god immune` is per
area. Stop with `live.ps1 -Stop`.

## Mission and hard constraints

Execute the actor-runtime refactor stage by stage, local-first. Unify **ownership/runtime**, not
behavior. Keep authored boss behavior (`Fight.Step`, `AtlasBossFight` subclasses, King loop),
packets/lockstep, the public `Game` facade and mod compatibility. No ECS, no universal `Entity`, no
giant behavior class, no permanent flag. One owner per action/body. Do not build/hot-reload during a
live soak; do not touch `Mods/`, `LocalExile-Mods`, `data/`, `Client/`, accounts/secrets, or
`src/GameServer.Patch/Properties/` (untracked user data).

Team Lead workflow: recon (`explore`) -> design review (`Software Architect`) -> implementation ->
diff review (`Code Reviewer`) -> suites + live -> docs/status. Verify every subagent claim in the code.

## Stage status

| Stage | Status | Key fact |
|---|---|---|
| 1 host + Gruthkul | delivered | one area pass; `AreaTick` removed; `Fight.Gate` gone |
| 2 Gruthkul model | delivered | per-fight `BossEncounter`/`PhaseController`; gate authoritative |
| 3 Atlas host | delivered | one `TickFight` per area; all viewers bound; executor swings |
| 4 static batches | delivered | all Act 6-10 static encounters on the host; gates gone |
| 5 King | delivered | one stored, cancellable fight task per instance and actor; dead hooks gone |
| 6 encounter contract | delivered | `IEncounter`/context/registry; all Act 6-10 + Atlas instance objects; adapter removed |
| 7 final validation | ready for review | scaffolding removed; suites/perf/live done; PR not opened |

## Read first for Stage 6

Do not start the contract stage from a compressed summary. Open:

- [06-encounter-contract.md](06-encounter-contract.md) — master plan;
- [06a-contract-and-registry.md](06a-contract-and-registry.md) — `IEncounter`/context/store/tests;
- [06b-game-facade-split.md](06b-game-facade-split.md) — moving helpers out of `Game`;
- [06c-mob-authoring.md](06c-mob-authoring.md) — data/hooks/code/encounter decision guide;
- [06d-migration-batches.md](06d-migration-batches.md) — family order and per-family evidence;
- [RESEARCH.md](RESEARCH.md#mmo-server-and-mob-ai) — TrinityCore/AzerothCore/EQEmu/Photon/EVE/Game AI
  Pro sources with authenticity notes.

The sub-plans repeat this list on purpose; if one is missing, stop and restore it before coding.

The Stage 6 plan also contains the concrete evidence table ([06d](06d-migration-batches.md#evidence-table)),
the fake-encounter test fixture ([06a](06a-contract-and-registry.md#tests)), and the public-hook
decision ([06c](06c-mob-authoring.md#public-hook-decision)).

## Current exact state

- Stage 7 code: `c53f0d90a` removed the dead `Tick`; `cb7134d05` `PerfBench boss` + host pass
  timings; `60ab26196` live co-op record; `50d20de7d` merged `upstream/main` `669e8003d`; the docs
  head follows it. Suite/perf/live numbers are in [07](07-final-validation.md).
- Batch A code: `1d7fbc64d` table + Gruthkul, `7773ebc65` Ryslatha, `7fcb91834` Abberath,
  `38f993814` Tukohama + Shavronne, `722e6b7e6` removed their `Gate`/old `Tick`.
- Batch B code: `48f82a455` Maligaro + Ralakesh, `7a06be2fd` removed their `Gate`/old `Tick`.
- Batch C code: `502ade1a6` Tolman + Gemling, `27b472138` Dawn/Dusk + side bosses,
  `dae8a4476` removed their `Gate`/old `Tick`.
- Batch D code: `b9528bd88` Shakari + Garukhan, `ef1fa2cc4` General Adus/Basilisk + Rotting Core,
  `334ce854c` removed their `Gate`/old `Tick`.
- Batch E code: `c746128e6` Plaguewing + Bannon, `10a3288e9` Avarius + Vilenta, `1b715f886`
  removed their `Gate`/old `Tick`.
- Dev tooling: `ecae712ca` party invite/accept in the client bridge.
- Stage 5 code: `1130db912` King `FightHost` + cancellation + `AreaDelay` registration fix + host
  tests, `10af62e5c` removed the four dead `IMonsterController` hooks.
- Stage 6 code: `2c8913104` `IEncounter`/`EncounterContext`/factory registry + `StaticEncounterAdapter`
  + host store/leaving/stop + tests; `3e9a834c5` Act 6 (Ryslatha/Abberath/Tukohama/Shavronne) as
  instance objects with no static fight store; `ff759f02b` Act 6 uses the context services and has no
  `using static Game`; `8c38a9a1f` Act 7 (Maligaro/Ralakesh/Gruthkul) instance objects + context;
  `04eecfe95` Act 8 (Tolman/Gemling/Dawn-Dusk/side bosses) instance objects + context, kill hooks
  routed through the live encounter; `857c85b9e` Act 9 (Shakari/Garukhan/Rotting Core/General Adus)
  instance objects + context, gates/`Use` through the live encounter; `a13eea7ca` Act 10
  (Plaguewing/Avarius/Vilenta) instance objects + context; `c3cb6f536` Atlas as the area encounter
  (wildcard `AllAreas`, no trailing `Tick`, no `Store`); `af90a3c92` removed the static encounter
  adapter and its test.
- Plan/docs: `8c3938b92` plan, `14c1f7c4b` review tightening, `ee08717e6` evidence/test additions,
  `a637a667f` Stage 5 handoff; the working tree is clean except the untracked
  `src/GameServer.Patch/Properties/`.
- Final Gateway suite on the Stage 6 tree: **1470 passed, 1 skipped, 0 failed** (1471 total);
  Data 47/47, Core 568/568; `mod-compat` 9 published mods, 0 missing server references.
- Stage 5 and Stage 6 are delivered (see [05](05-king-in-the-mists.md#evidence) and
  [06d](06d-migration-batches.md#evidence-table)). Stage 7 is validated on the merged head
  (`50d20de7d`, `upstream/main` `669e8003d`) and ready for review; the PR is not opened. King stays
  on its `FightHost` (exception).

## Stage 7 progress (2026-12-04)

- Data 47/47, Core 568/568, Gateway **1470 passed, 1 skipped, 0 failed** (1471) on `c53f0d90a`.
- PerfBench (Release): planner 701.477 µs/step (ref 728), busy 156.017 ms/game second (78-160 band),
  2.157 MB/s, gen0 0.499/s, gen2 0, pause 0.546 ms/s.
- `PerfBench boss` (Release, two runs): 84.249/85.825 ms CPU per game second, 1.75/1.90 MB/s,
  gen0 0.399/s, gen2 0, pause 0.210/0.266 ms/s; host pass avg 0.023/0.022 ms, peak 0.662/0.611 ms
  (303/304 passes, 0 skipped); area frame step avg 0.434/0.446 ms, peak 1.789/1.993 ms; executor
  62/62 started/completed, invariant ok; phases completed 2. Slowest: ailments ~1.2 ms, stats
  ~0.65 ms, encounter host ~0.61 ms, monster AI ~0.28-0.35 ms.
- Live co-op (2026-12-04, 3.29.3c build 328126, party 257): Gruthkul before/after the 50% enrage,
  same cast hex to both, one controller, leave/re-enter; level-1 Shaper in `2_7_9`, 75% gate clamped
  at 6738/8985, bullet-hell `0x01af` hits and the `0x4003` cast to both, one `fight started`; Act 6-10
  rows from Stage 4 stand; King's limitations stand. Details in [07](07-final-validation.md).
- Final integration: merged `upstream/main` `669e8003d` at `50d20de7d` (only `GameModule.Load`
  conflicted). Data 47/47, Core 568/568, Gateway **1486 passed, 1 skipped, 0 failed** (1487),
  `mod-compat` 9/0. Perf: planner 818.562 µs/step (728 reference, within ±20%), busy
  187.301/226.368 ms/s (pre-merge refactor 156.017; delta is upstream/main; 15 s warm-up invalid),
  boss 92.127 ms/s, host avg 0.028 ms / peak 1.269 ms, executor invariant ok. Live co-op re-run on
  the merged head: Gruthkul and Shaper 75% again same hex, one controller/fight start. Docs scan
  (`upstream/main..HEAD`): 67 advisory new-link reviews (the research pack's hosts), no blocker.
- Open: the PR itself (no push/PR; not asked).

## Next exact actions

1. Keep `SESSION.md` current after each commit.
2. Open the PR only when the user asks; it must state the tested base `669e8003d` and head
   `50d20de7d`+docs, the suite counts, perf numbers and the known limitations above.

## Research links (read in full; details/limits in RESEARCH.md)

Migration:
- Strangler Fig — https://martinfowler.com/bliki/StranglerFigApplication.html — gradual replacement;
  keep old path callable, remove transitional architecture.
- Branch by Abstraction — https://martinfowler.com/bliki/BranchByAbstraction.html — one abstraction,
  move clients, delete old supplier.
- Parallel Change — https://martinfowler.com/bliki/ParallelChange.html — expand/migrate/contract;
  never leave two owners.
- Legacy Seam — https://martinfowler.com/bliki/LegacySeam.html — seam/enabling point; a seam that
  edits every boss is a rewrite.
- Feature Flag — https://martinfowler.com/bliki/FeatureFlag.html — temporary only; retired.
- Characterization Testing — https://michaelfeathers.silvrback.com/characterization-testing —
  record actual behavior, including bugs.

Runtime/ownership:
- Game Loop — https://gameprogrammingpatterns.com/game-loop.html — fixed update; no wall clock.
- Update Method — https://gameprogrammingpatterns.com/update-method.html — one update per frame;
  order is significant; dormant objects separate.
- Single Writer — https://mechanical-sympathy.blogspot.com/2011/09/single-writer-principle.html —
  one execution context owns the state; gates/per-player ticks are multiple writers.
- State — https://gameprogrammingpatterns.com/state.html — small authored FSMs are fine; not a
  whole AI architecture.
- Game AI Pro ch.5 — https://gameaipro.com/papers/structural-architecture-tricks-of-the-trade.html —
  hierarchy/modularity, no single architecture.
- Siu/Butler/Zook boss model — https://doi.org/10.1609/aiide.v12i2.12891 — authored behavior +
  separate world state/encounter direction.

MMO server/mob AI (Stage 6; full list in `RESEARCH.md#mmo-server-and-mob-ai`):
- TrinityCore `CreatureAI` — https://github.com/TrinityCore/TrinityCore/blob/master/src/server/game/AI/CreatureAI.h —
  per-creature object + lifecycle hooks.
- TrinityCore `ScriptedAI`/`BossAI` — https://github.com/TrinityCore/TrinityCore/blob/master/src/server/game/AI/ScriptedAI/ScriptedCreature.h —
  `EventMap`/`TaskScheduler`/`SummonList` on top of the same contract.
- TrinityCore `SmartAI` — https://github.com/TrinityCore/TrinityCore/blob/master/src/server/game/AI/SmartScripts/SmartAI.h —
  data-driven event/action/target for most mobs.
- AzerothCore SmartAI — https://www.azerothcore.org/wiki/introduction-to-smartai — data first,
  C++ only for complex bosses.
- EQEmu — https://github.com/EQEmu/Server — per-NPC AI/hate list, domain-split files.
- Photon MMO backend — https://blog.photonengine.com/building-a-seamless-mmo-backend-across-machines/ —
  area/node ownership and handoff.
- Overwatch ECS (GDC 2017) — https://www.gdcvault.com/play/1024001/-Overwatch-Gameplay-Architecture-and —
  ECS works when the whole simulation is designed around it; not a drop-in.
- Game AI Pro Modular AI — http://www.gameaipro.com/GameAIPro3/GameAIPro3_Chapter08_Modular_AI.pdf —
  hybrid/modular AI, not one god architecture.

Async/hot reload:
- TAP — https://learn.microsoft.com/en-us/dotnet/standard/asynchronous-programming-patterns/task-based-asynchronous-pattern-tap
- Keep async methods alive — https://learn.microsoft.com/en-us/dotnet/standard/asynchronous-programming-patterns/keep-async-methods-alive
  — `_ = Run` is a lifetime bug.
- Task cancellation — https://learn.microsoft.com/en-us/dotnet/standard/parallel-programming/task-cancellation
- Task exceptions — https://learn.microsoft.com/en-us/dotnet/standard/asynchronous-programming-patterns/task-exception-handling
- Assembly unloadability — https://learn.microsoft.com/en-us/dotnet/standard/assembly/unloadability

Stage 4 applied: binding table = Branch by Abstraction/Legacy Seam; per-class characterization;
`Bind` only per-player state (State/Update Method); atomic switch + later gate removal (Parallel
Change). Stage 5 rows: Keep async, cancellation, unloadability, State. Stage 6 rows: per-entity
contract (TrinityCore/EQEmu), data-first mobs (SmartAI), facade split (Legacy Seam/Branch by
Abstraction), no ECS.

## Important nuances (verified in code/live — do not relearn)

Host/pass:
- `AreaEncounterHost` runs one async pass per area as the runner inside `AsPlayer`; a busy pass
  skips. `EncounterPass` stores the task and observes faults.
- Binding table: `EncounterBinding(Area, Name, Bind?, Step)`, plain static `Dictionary`, replace at
  the same index by `(Area,Name)`; **no `RuleTable`** (string keys are not reference identity).
  `Bind` runs for every `ActivePlayers` viewer before `Step`; `Bind` is null for Ryslatha/Tukohama/
  Shavronne; Abberath's `Bind` is `SyncGatesForPlayer` only.
- Bars/scene markers are **area broadcasts**: `ShowBossLifeBar` -> `SendWorldRecord` -> `AreaDelta`
  delivers to every viewer and `BossLifeBarRecord` replays on join. Do not re-send them per viewer
  in `Bind`. `EnsureBossBar` stays in `Step`.
- `AreaFrames.View` does not filter `Paused` or `PlayerSent`; `AreaAiPlayerCurrent` does (Instance,
  Closed, Leaving, PendingTransfer, PlayerSent, current `PlayerUpdatesState`). `IsMonsterRunner`
  is kept because it rebuilds the instance's walks when the view changes.
- `AsPlayer` sets `AreaUpdateContext`/`ProjectileOutputGuard`/`ActingPlayer`; an async builder
  restores the caller context (verified with a probe), so no host-local restore is needed.

King:
- `KingInMists.Hosts` (`RuleTable<InstanceState, FightHost>`) stores one task per actor id; a live
  duplicate `Bind` is a no-op, a completed entry is replaced. A form swap is a new id and starts its
  own fight while the old one exits through `Present()`. `FightHost.Run` observes the task and
  `finally` removes its entry.
- `CleanupOnUnload` (owned by the Game lifetime) calls `FightHost.Stop()`: cancel + clear, before
  `RuleTables.Empty`. A cancelled `Fight.Run` goes through `ResetOnStop`, which clears
  `KingGrace`/`RitualGrace`/`ScriptHeld`/`BusyUntil`, portent stacks, and the intro/ritual buffs; an
  unload mid-maze would otherwise leave the actor held forever for the next load.
- `Game.AreaDelay` disposes its cancellation registration when the frame wait ends; a fight-long
  token would otherwise keep one registration per wait.
- Do not cancel the host when one player leaves: `Present()` ends that fight and the instance may
  still be watched. The captured player is still the owner (known co-op limitation).
- `/goto AzmeriLeagueBoss` gave the second party member its **own** instance (like
  `MapWorldsShapersRealm`), so the shared-instance co-op owner-leave check is not reachable that way.

Contract/host (Stage 6):
- `IEncounter`/`EncounterContext`/`EncounterRegistration` live in `EncounterContract.cs`; the host API
  is on `Game` in `AreaEncounterHost.cs` (`RegisterEncounter`, `RegistrationsFor`, `RunEncounterRows`,
  `LiveEncounter`, `EncounterLeaving`, `StopEncounters`, `CleanupEncounters`).
- One live object per `(area instance, registration name)`; `Register` replaces the factory in place
  and never the live object. `Bind` runs for every active viewer before the single `Step`; a busy pass
  skips. The context is created with the object and carries `Area`/`Instance`/`Rng`/`Output`/`Formulas`.
- `EncounterOutput` (`SendWorldRecord`, `AreaDelay`) and `EncounterMath` (`InGracePeriod`,
  `ActionFactor`) delegate to today's `Game` helpers. The context property is `Formulas`, not `Math`:
  a fight property named `Math` would shadow `System.Math` and break every `Math.Round`.
- Act 6 has no `using static Game`; remaining framework statics are qualified (`Game.CurrentGameWork`,
  `Game.Monsters`, `Game.SpawnMonster`, `Game.Scenes`). `Act6To8Driver`/`CampaignBossHelpers`/`Program`
  static usings stay (stateless helpers).
- `StaticEncounterAdapter.Leaving` is a no-op, so a family's old per-class `PlayerLeaving` row must be
  removed in the same commit as its `IEncounter` migration. The single host route is registered in
  `GameModule.Load`; its position is earlier than the old per-class rows (watch handlers that read
  state a later row clears).
- Act 6: the authored `Fight` stays lazy (created when a boss exists) but is a field on the encounter,
  and per-player exposures are per-encounter dictionaries. On a reload the old encounter `Stop`s and
  the next pass creates a new one (same as the old cleared static store), so the fight continues with
  one step; a kept re-entry starts no duplicate.
- Act 7: Maligaro/Ralakesh follow the same lazy-fight pattern (Maligaro's `HasBoss` includes the
  pre-placed Black Death/Fidelitas). Gruthkul's `Fight` keeps the `BossEncounter` model but is owned
  by the `GruthkulEncounter` object; the static `Tick` fallback is gone, and `Leaving`/`Stop` release
  the same exposures/slows as before. `BossCombat` adds the per-player debuff and visibility/shield
  wrappers the family needs.
- Act 8: Tolman creates its fight on the first pass (the event starts from a quest flag); Gemling's
  kill hook reaches the live encounter through `Game.TryGetLiveEncounter`, so there is no second
  store. The side bosses register one encounter per area with the area captured by the factory, and
  the Toxic Conduits hook creates the state if absent. Dawn/Dusk register one object per area and
  branch on `runner.Layout.Id` in `Step`.
- Act 9: Shakari/Garukhan/Rotting Core follow the lazy-fight pattern; Garukhan and General Adus keep a
  per-viewer `Bind` for their gates. Adus registers one encounter per area with the area captured and
  the mummy `Use` event routes through `Game.TryGetLiveEncounter`; the Kira kill hook only grants
  flags and needs no encounter. `EncounterOutput.SendWorldCreate` was added for the mummy chest.
- Act 10: Plaguewing creates its fight on the first pass (Bannon's defense starts by proximity);
  Avarius is lazy; Vilenta keeps the per-viewer door `Bind`. The Plaguewing kill hook only grants
  `a10q1-RescuedBannon`; the fight's own cleanup runs from `Stop`/`Step`.
- Atlas: `AtlasEncounters` is the wildcard (`EncounterRegistration.AllAreas`) row, so it runs in every
  area after that area's exact rows (the old trailing call's position). Its `fights` dictionary is the
  encounter's field; `Tick`/`TickFight` moved into it, `Bind` is a no-op because `Step` binds every
  viewer before stepping each fight, and `Stop`/`Leaving` own the fight and player-effect cleanup.
  `AtlasBosses.CreateFight` and the 15 subclasses are unchanged. The static adapter path is gone.

Atlas:
- `AtlasBossFight.Bind` is per player; the ctor no longer pre-adds `bound` (creator bar fix);
  `players.Contains` prevents double append. `Stop` locks `players`, clears `players`/`bound`, and
  cancels the executor slot in the **creation area**.
- `SwingWith` = `CancelOwned` + executor `Start`; mutations inside the accepted task. This preserves
  Sirus multi-blast steps (plain `Start` would reject all but the first).
- Sirus: static `Sirus.Fight` owns `AtlasExilesBoss5` (`GameModule.cs:182`); `SirusFight` covers
  Gauntlet/Standalone/Mirage; `AtlasBossController.Matches` excludes all `Sirus.IsActor`.
- Spawned/aggro boss bar can be sent twice on the spawn frame (AI pass + Bind): pre-existing,
  idempotent; the bar is delivered.
- Private arenas (`MapWorldsShapersRealm`) do **not** accept party travel via `/goto`; co-op was
  checked on the same Atlas fight in a campaign instance (`2_7_9`).

Static encounters:
- Per-player `AreaTick` was also the per-player setup: `EnsureBossBar`, `SyncGatesForPlayer`,
  `BindSceneMarkers`. Split: `Bind` only for genuinely per-player state (Abberath arena gates);
  markers/bar stay in `Step`. Register the binding **and** remove the `AreaTick` row in the same
  commit, or the fight steps twice. `Act6To8SideBossPolish` has **6** areas.
- Kill hooks (`GemlingLegionEncounter.OnMonsterKilled`, `Act6To8SideBossPolish` Toxic Conduits) must
  not mutate the fight from the event: they only enqueue the death in a `ConcurrentQueue`, and the
  host `Step` applies it next frame. This is what lets the batch remove the `Gate` instead of
  keeping a second writer.
- Batch D: Garukhan and General Adus have real per-viewer state, so their `Bind` is
  `SyncGatesForPlayer` (sandwall gates / Refinery doors). Shakari and Rotting Core are `null`.
- General Adus Vastiri Desert: `Use` only calls `RequestMummyEvent` (`Interlocked`), and the host
  starts the event on the next `Step`; the `PlayerEntered` hook was removed because the host's
  `EnsureMummyChest` creates the chest on its first pass. The Kira kill hook only grants quest
  flags, so it needs no queue.
- Batch E: Plaguewing (`Fight` always exists because the Bannon defense starts by proximity) and
  Avarius are `Bind = null`; Vilenta binds the per-player arena doors. The Plaguewing kill hook only
  grants `a10q1-RescuedBannon`.
- Stage 4 audit: no `AreaTick` remains in `Act6To8Encounters`/`Act9To10Encounters`; the remaining
  `*Encounter` ticks/gates are the out-of-scope hybrid bosses and Gruthkul's test fallback.
- Tolman waves advance immediately on spawn because the buried wave adds live in
  `Area.DormantMonsters`, not `Area.Monsters`, so the existing `Alive` check sees none; the same
  check is in the pre-host `Fight.Step`. Reproduce on base before calling it a regression.
- Gruthkul `Tick`/`HostStep` share `StepOnce`; `Tick` remains as a fallback after the host move.

Live tooling:
- Party: `party:invite <name>` sends C→S 0x93 with compact `WStr`; `party:accept [id]` sends C→S
  0x95 (6 bytes, u32 BE). The invite is accepted server-side without a readable S→C 0xa9 in the
  bridge (the hook is unreliable); the first party after a Gateway restart is id **257**
  (`nextId` starts at 0x100 and `Allocate` pre-increments). For later parties pass the known id,
  or re-add a temporary `[party]` log in `PartyRoster.InviteHuman`. This formed a real 2-player
  party (`Party bonus (2 players)`).
- Frida bridge needs frida 17.9.1 with `frida.RPCException` read from `frida.core`; `.venv` is
  local (gitignored). Local accounts: `offline` (GruthkulTest), `offline2` (GruthkulBuddy),
  `offline3` (GruthkulSaved), passwords `localdev1/2/3`. Log in with `login:offline2` /
  `login:offline3`; `login:offline` always means the `offline` account (a wrong password returns
  result 6).
- Useful commands: `/god immune`, `/set_level 90`, `/set_stat physical_damage_+% <n>`, `/kill <id>`,
  `/spawn_mob <row@level>`, `/goto <area>`, `/tp x y`.
- On the 3.29.3c hotfix client (build 328126) the Frida bridge worked for login/play/chat/party/
  `/goto`/`/god`/`/set_stat`/`object:interact`, then began throwing `Unsupported client: frame code
  differs from 3.29.3c` after `/com kill`/`/com set_stat`; a freshly started client worked again.
  `/kill` reports `Nothing killed` on a phased boss: force the phase with `/set_stat` plus
  `object:interact` (default attack 0x0102) instead. `party:accept` needs the id (first party 257):
  `{"command":"party:accept","party":257}` through `client_control.py --stdio`.

Open:
- "Boss runs in place" reported during co-op; movement code untouched. `CastAction` orders a
  zero-length walk at the boss's cell for casts. Reproduce on base `18ec3c584` with the same
  area/seed before calling it a regression.
- Black Death (`2_7_5_map`) stayed at `2534/101122` under repeated `/kill` after the first hit took
  her to 2.5%; Gemling uniques stopped at 20% or 1000 life. The classes set no `OnNonLethalZero`,
  and the ownership move did not change the damage path; `/kill all` still kills most map uniques.
  Reproduce with normal player damage on base `18ec3c584` before calling it a bug.
- The public `Tick` fallback was deleted for Batches A-B; mod-visible API risk is recorded in the
  stage doc.

## Evidence / suites

- Stage 6 contract (06a): focused 26/26; full Gateway **1471 passed, 1 skipped, 0 failed** (1472) on
  `2c8913104`; Data 47/47, Core 568/568.
- Stage 6 Atlas + exit: final Gateway **1470 passed, 1 skipped, 0 failed** (1471) on `af90a3c92`;
  live Shaper `fight started` + `uses area skill 0x4003`, a spawned second Shaper with its own fight.
  The wildcard row replaced the trailing `AtlasBosses.Tick`; the static adapter and its test are
  deleted.
- Stage 6 Act 10: full Gateway **1471 passed, 1 skipped, 0 failed** (1472) on `a13eea7ca`; live solo:
  Vilenta Dash/GeometryAttackRight/Melee + door Bind; Avarius RapidProjectile/Cleave/Melee; Bannon
  defense Wave 1 -> Plaguewing kill -> `a10q1-RescuedBannon` and cleanup.
- Stage 6 Act 9: full Gateway **1471 passed, 1 skipped, 0 failed** (1472) on `857c85b9e`; live solo:
  Shakari P1 Melee/TailStrike; Garukhan Melee/Cascade/Charged Dash; DoedreSoul WandStrike/Pillar/
  Zombies/Screech; General Adus Melee/Quake/Living Bomb. Mummy chest created; its wave `Use` run not
  repeated (`open=2` in the kept instance).
- Stage 6 Act 8: full Gateway **1471 passed, 1 skipped, 0 failed** (1472) on `04eecfe95`; live solo:
  Gemling T1 casts + `/kill all` -> Tier 2; Dawn Bladefall/Ion Cannon/Thrown Shield; Dusk
  Barrage/Glaives/Cold Flame Dash; Tolman event + Waves 1-3; Toxic Conduits -> Towering Aberration.
- Stage 6 Act 7: full Gateway **1471 passed, 1 skipped, 0 failed** (1472) on `8c38a9a1f`; live solo:
  Gruthkul `controller active` + `Upheaval`/`Despair Wave 1`; Maligaro `Sanctum controller active` +
  `Teleport Slam`; Ralakesh/Greust `controller active` + `[Greust] Spear Barrage`.
- Stage 6 context (06b): focused 19/19; full Gateway **1471 passed, 1 skipped, 0 failed** (1472) on
  `ff759f02b`; Data 47/47, Core 568/568. Live Ryslatha after the split: one controller, `Parasite
  Spit`, `Spawn Eggs`.
- Stage 6 Act 6: full Gateway **1471 passed, 1 skipped, 0 failed** on `3e9a834c5`; live solo (real
  client) Ryslatha `controller active` + `Parasite Spit`, Abberath jump-out markers + `Meteor
  Upheaval`, Tukohama `Sunder`, Shavronne `Lightning Pulse`/`Summon Tome`/`Barrage`; hot reload
  unloaded/loaded Game mid-Ryslatha (19:19:58/19:20:01) with one action cadence after; leave/re-enter
  made no duplicate controller. No `failed`/unobserved line.
- Stage 5: full Gateway 1469 passed / 1 skipped / 0 failed (1470) on the Stage 5 tree; Data 47/47,
  Core 568/568; `KingFightHostTests` 2/2; `mod-compat` 9 mods, 0 missing.
- Stage 5 solo (real client, `Game_KING_BASIC=0`): one controller line for the phase-1 humanoid and
  one for the treant; intro barks, phase-1 casts/movement, maze at 49% (one-hit dev stat; rituals
  skipped by the one-hit path), husk 25%, treant casts, kill and Unlight Altar creation.
- Stage 5 leave/reload: leaving mid-fight stopped the owner's fight; hot reload unloaded Game at
  18:45:05 and loaded it at 18:45:08, the old actor made no action after 18:45:02, no failed line,
  and a post-reload spawn started one fresh phase-1 controller. No new controller on kept re-entry.
- Stage 5 co-op attempt: party 257 formed; the second player's `/goto AzmeriLeagueBoss` created its
  own instance, so each instance ran exactly one controller and the shared owner-leave check was not
  reachable; the captured-owner limitation stands.
- Stage 4 Batch A: focused 25/25; full Gateway 1466 passed / 1 skipped / 0 failed on the final
  `722e6b7e6` (1467 total).
- Solo: Ryslatha `Parasite Spit`; Abberath `Meteor Upheaval` + markers; Tukohama `Sunder`;
  Shavronne `Lightning Pulse`/`Summon Tome`. One controller per instance.
- Co-op Abberath: party instance 2; B got all jump-out markers; one fight; bind path exercised.
- Stage 4 Batch B: focused 24/24; full Gateway 1466 passed / 1 skipped / 0 failed on `7a06be2fd`
  (1467 total).
- Solo Maligaro (`2_7_5_map`): one controller, `Whirling Blades`/`Teleport Slam`/`Telekinetic
  Blades`; `/kill` clamped at 66% and `Vanished -> Black Death` with her `Caustic Mortar Barrage` and
  `Caustic Nova`.
- Solo Ralakesh (`2_7_7`, Greust): one controller, `Spear Barrage`; `/kill` clamped at 50%,
  possession + `Blessing heal`, then kill and one `Ralakesh avatar defeated` cleanup.
- Co-op Ralakesh: party 257, B `transfer: joins party instance 4`, one controller, the same cast
  packet hex to both connections, phase and kill once for the instance.
- Stage 4 Batch C: focused 24/24; full Gateway 1466 passed / 1 skipped / 0 failed on `dae8a4476`
  (1467 total).
- Solo Tolman: event started, Waves 1-3, `/kill all` ended with `Tolman defeated; a8q6-KilledBoss
  granted`; waves advance immediately because the buried adds are in `DormantMonsters` (pre-existing).
- Solo Gemling: T1 casts + Captain taunt; `/kill all` -> `3 fallen -> 5 survivors healed ... Tier 2`,
  `Restore Life`/`Full heal`, then T2 casts; kill hook is deferred to the host.
- Solo Dawn/Dusk: one controller each; `Bladefall`/`Ion Cannon`/`Thrown Shield`/`Divine Fire Beam`
  and `Barrage`/`Curved Glaives`/`Cold Flame Dash`/`Carpet Bomb Mortar`.
- Solo Titucius: `[Titucius] Shield Charge`; Toxic Conduits: 5 Aberrations -> one Towering
  Aberration via the deferred kill hook.
- Co-op Dawn: party 257, B joins party instance 4, one controller, the same cast hex to both
  connections.
- Stage 4 Batch D: focused 24/24; full Gateway 1466 passed / 1 skipped / 0 failed on `334ce854c`
  (1467 total).
- Solo Shakari: `[Shakari P1] Melee`/`ShakariTailStrike`.
- Solo Garukhan: Kira spawned; `chase`/`Melee`/`GarukhanTornadoCascade`/`ChargedDash`; gate `Bind`
  path ran (no sandwall placements in this seed).
- Solo General Adus: `Melee`/`QuakeSlam`/`LivingBomb`; Refinery gate `Bind` ran.
- Solo Basilisk: melee/`IguanaProjectileBasilisk`/`EmptyActionSpellBasilisk`, `basilisk_slow`.
- Solo Vastiri: host created `MummyEventChest`; `object:interact` requested the event, waves 1-3,
  chest opened and `Storm Blade` dropped once.
- Solo Rotting Core: `DoedreSoul` wand strikes, stone pillar vulnerability, zombies, `DoedreScreech`.
- Co-op Garukhan: party 257, B joins party instance 3, same cast hex for `Melee`/`ChargedDash` on
  both connections.
- Stage 4 Batch E: focused 24/24; full Gateway 1466 passed / 1 skipped / 0 failed on `1b715f886`
  (1467 total).
- Solo Plaguewing: Bannon defense Wave 1, `/kill all` cleared waves/Herald, Plaguewing
  `chase`/`Melee`/`MonsterLeapSlamCausticCloudPlaguewing`, kill -> Bannon rescued flag.
- Solo Avarius: controller synced, 7 native skills, RapidProjectile/Cleave/Melee; `/kill` clamped at
  66% and animated 2 Corrupted Guardians.
- Solo Vilenta: controller synced, 12 native skills, Dash/Melee/GeometryAttackRight.
- Co-op Vilenta: party 257, B joins party instance 4, same packet hex for XMortar/Melee/Sunder on
  both connections.
- Stage 3: full Gateway 1465/1466; Shaper `started=14 completed=14 invariant=ok`; Maven
  `started=47 completed=46 active=1`; co-op bind path; hot reload resets the fight.
- Stage 2: enrage once at 50% (`337554 -> 168777`); hot reload restores `enraged=True` with no
  second `sub-50`.
- Stage 1: Data 47/47, Core 568/568, AI 133/133, Gateway 1463/1464; solo + co-op + trace + reload.

## Commits / rollback

- Stage 6: `2c8913104` contract + registry + adapter + tests; `3e9a834c5` Act 6 instance objects;
  `ff759f02b` Act 6 context services (no `using static Game`); `8c38a9a1f` Act 7 instance objects +
  context (no `using static Game`, Gruthkul `Tick` removed); `04eecfe95` Act 8 instance objects +
  context (kill hooks through the live encounter); `857c85b9e` Act 9 instance objects + context
  (gates/`Use` through the live encounter); `a13eea7ca` Act 10 instance objects + context;
  `c3cb6f536` Atlas area encounter + wildcard; `af90a3c92` adapter removal.
- Stage 5: `1130db912` King host + cancellation + `AreaDelay` registration fix + tests;
  `10af62e5c` removed the four dead controller hooks.
- Stage 4: `1d7fbc64d`, `7773ebc65`, `7fcb91834`, `38f993814`, `722e6b7e6` (Batch A);
  `48f82a455`, `7a06be2fd` (Batch B); `502ade1a6`, `27b472138`, `dae8a4476` (Batch C);
  `b9528bd88`, `ef1fa2cc4`, `334ce854c` (Batch D); `c746128e6`, `10a3288e9`, `1b715f886` (Batch E);
  tooling `ecae712ca`.
- Stage 3: `a10bf5e26`, `d5c3c3aa7`, `baa5eddb9`, `974c2bb1d`, `f32433cf6`; docs `6f8a2f5e0`,
  `7b4fb00ce`.
- Stage 2: `e3fc6e498`, `1cc4e193f`, `8d1f47d76`; docs `81f28b9d5`.
- Stage 1: `410960d81`, `1c4c8ae05`, `55d1e6efd`; docs `f8d3c666c`.
- Rollback a static class: revert its commit to restore the `AreaTick` row; the table is
  independent. Stage 3 reverts newest-first; stage 2/1 as listed above.

## Open questions for the next session

- Stage 5/6 answered: the King stores/cancels its task; the encounter store is keyed by `GameArea`
  (`AreaEncounterRuntime`), one object per `(instance, name)`, cleared by `CleanupEncounters` on
  unload; `PlayerLeaving` is one `Game.EncounterLeaving` row; all Act 6-10 families and Atlas are
  `IEncounter` objects; the static adapter is deleted; Atlas runs as the `AllAreas` wildcard row.
- Stage 7: confirm no temporary scaffolding remains (any `using static Game`/static `Fight` store in a
  migrated family, the old `BossEncounter.Tick` seam, `AreaTick` rows for migrated classes).
- Stage 7: run the boss-scale performance pass (`PerfBench` planner/busy) and record before/after.
- Stage 7: the private-arena co-op sample (Abberath/Act 6 and Atlas) still needs the map-device/portal
  travel path; `/goto` gives the second player its own instance.
- Stage 7: update [Agents/status/monsters.md](../../../status/monsters.md) and
  [07-final-validation.md](07-final-validation.md) with the final matrix.
