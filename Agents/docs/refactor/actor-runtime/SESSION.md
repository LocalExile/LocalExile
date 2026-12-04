# Session state — actor-runtime refactor

Updated: 2026-12-04 (Stage 4 Batches A-C closed; Batch D next; full Gateway suite green)
Branch: `refactor/actor-runtime-stage-1`; HEAD `dae8a4476`
Local base: `18ec3c584` (planning docs head); no PR, no push.
Docs: `Agents/docs/refactor/actor-runtime/` (`PLAN.md`, `00`-`06`, `RESEARCH.md`, this file).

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
| 4 static batches | in progress | Batches A-C closed (Act 6-8); Batch D next |
| 5 King | planned | store/cancel the long task |
| 6 final validation | planned | remove scaffolding, full matrix |

## Current exact state

- Batch A code: `1d7fbc64d` table + Gruthkul, `7773ebc65` Ryslatha, `7fcb91834` Abberath,
  `38f993814` Tukohama + Shavronne, `722e6b7e6` removed their `Gate`/old `Tick`.
- Batch B code: `48f82a455` Maligaro + Ralakesh, `7a06be2fd` removed their `Gate`/old `Tick`.
- Batch C code: `502ade1a6` Tolman + Gemling, `27b472138` Dawn/Dusk + side bosses,
  `dae8a4476` removed their `Gate`/old `Tick`.
- Dev tooling: `ecae712ca` party invite/accept in the client bridge.
- Docs: `04` + `SESSION.md` modified, uncommitted; last docs commit `a1340caf8`.
- Full Gateway suite on `dae8a4476`: **1466 passed, 1 skipped, 0 failed** (1467 total); focused
  Batch C set 24/24.
- Next: Batch D (`ShakariEncounter`, `GarukhanKiraEncounter`, `RottingCoreSoulsEncounter`,
  `GeneralAdusBasiliskEncounters`).

## Next exact actions

1. Wait for the suite; commit `docs(actor-runtime): record the Batch C host evidence` (stage doc,
   SESSION, PLAN if needed).
2. Batch D: read each class; split genuinely per-player setup into `Bind`; register atomically with
   removing the `AreaTick` row; keep `Tick`/`Gate` as rollback; solo + co-op; then batch-end delete
   `Gate`/`Tick`. `GeneralAdusBasiliskEncounters` has three areas and entry/use events; check
   whether they are kill/entry hooks like Batch C.
3. Batch E (Act 10): `PlaguewingBannonEncounter`, `AvariusReassembledEncounter`, `VilentaEncounter`.
4. Stage 4 close: lifecycle audit, docs, status line.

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

Async/hot reload:
- TAP — https://learn.microsoft.com/en-us/dotnet/standard/asynchronous-programming-patterns/task-based-asynchronous-pattern-tap
- Keep async methods alive — https://learn.microsoft.com/en-us/dotnet/standard/asynchronous-programming-patterns/keep-async-methods-alive
  — `_ = Run` is a lifetime bug.
- Task cancellation — https://learn.microsoft.com/en-us/dotnet/standard/parallel-programming/task-cancellation
- Task exceptions — https://learn.microsoft.com/en-us/dotnet/standard/asynchronous-programming-patterns/task-exception-handling
- Assembly unloadability — https://learn.microsoft.com/en-us/dotnet/standard/assembly/unloadability

Stage 4 applied: binding table = Branch by Abstraction/Legacy Seam; per-class characterization;
`Bind` only per-player state (State/Update Method); atomic switch + later gate removal (Parallel
Change). Stage 5 rows: Keep async, cancellation, unloadability, State.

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
- Stage 3: full Gateway 1465/1466; Shaper `started=14 completed=14 invariant=ok`; Maven
  `started=47 completed=46 active=1`; co-op bind path; hot reload resets the fight.
- Stage 2: enrage once at 50% (`337554 -> 168777`); hot reload restores `enraged=True` with no
  second `sub-50`.
- Stage 1: Data 47/47, Core 568/568, AI 133/133, Gateway 1463/1464; solo + co-op + trace + reload.

## Commits / rollback

- Stage 4: `1d7fbc64d`, `7773ebc65`, `7fcb91834`, `38f993814`, `722e6b7e6` (Batch A);
  `48f82a455`, `7a06be2fd` (Batch B); `502ade1a6`, `27b472138`, `dae8a4476` (Batch C); tooling
  `ecae712ca`.
- Stage 3: `a10bf5e26`, `d5c3c3aa7`, `baa5eddb9`, `974c2bb1d`, `f32433cf6`; docs `6f8a2f5e0`,
  `7b4fb00ce`.
- Stage 2: `e3fc6e498`, `1cc4e193f`, `8d1f47d76`; docs `81f28b9d5`.
- Stage 1: `410960d81`, `1c4c8ae05`, `55d1e6efd`; docs `f8d3c666c`.
- Rollback a static class: revert its commit to restore the `AreaTick` row; the table is
  independent. Stage 3 reverts newest-first; stage 2/1 as listed above.

## Open questions for the next session

- Does Batch D have any genuinely per-player setup (blockers/private entities), or is `Bind` null?
- Which static classes use `ActivePlayers` for per-viewer sends that must stay in `Step`?
- `GeneralAdusBasiliskEncounters` has three areas and entry/use events: do those events mutate the
  fight (needing a host queue like Batch C's kill hooks) or only set instance flags?
- Is a real-client co-op action sample still needed for Abberath, or is the marker/bind proof enough?
