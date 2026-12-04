# 05 - King in the Mists and the ownership cleanup

Status: delivered. Depends on [04](04-static-encounter-batches.md). Parent: [PLAN.md](PLAN.md).

## Goal

Give the King in the Mists a single owned lifecycle, then remove the ownership scaffolding that no
longer drives anything.

The King is not rewritten into a state machine. It is the largest authored script in the module
(1 852 lines, a 20 Hz loop with fetishes, a maze, dashes, a ritual and three forms), and a rewrite
would put the most fragile fight at the end of a refactor. The stage instead applies the same rule
as the rest of the plan: **one owner, no fire-and-forget, cancellable on unload**.

## Non-goals

- No rewrite of `Fight.Run` into `Step`/`Act`/`Intermission`.
- No change to the ritual, maze, fetish, dash or phase logic.
- No new boss content or balance change.
- No data move to `world.db`.
- No migration of the hybrid campaign bosses listed in [00-context.md](00-context.md).

## Current state

- `KingInMistsController.Bind` (`MonsterControllers.cs:62-68`) calls `KingInMists.Begin` for the
  boss.
- `KingInMists.Begin` (`KingInMists.cs:254`) resets portent stacks and runs
  `_ = new Fight(player, id, m).Run()` (`:262`).
- `Fight` (`:380`) runs one long async `Run` (`:412`):
  - intro and phase 1 in `while (true)` with `await AreaDelay(player, 0.05)` (`:494-496`);
  - `RunMaze` (`:1800`), phase 3, ritual immunity (`:1162`);
  - `Present()` (`:1940`) exits when the owner leaves, the boss dies, or the actor is replaced.
- `AreaDelay` (`PlayerTimers.cs:63`) supports a `CancellationToken`; the King's calls do not pass
  one today. On module unload the timers are dropped, so a pending `AreaDelay` may never complete
  and the task can leak.
- There is no direct King test suite; `LockstepMonsterTests` covers sequence helpers only.
- `IMonsterController` still exposes `Tick`, `OnDamaged`, `OnAddDied`, `OnPlayerLeft` and
  `Cleanup`; none has a caller after stages 1-4.

## Design

### 1. Host-owned fight task

Add a per-instance store in `KingInMists`:

```
sealed class FightHost
{
    public readonly Dictionary<uint, Fight> Fights = [];
    public readonly CancellationTokenSource Stop = new();
}

static readonly RuleTable<InstanceState, FightHost> Hosts = new();
```

- `Begin(player, id)` gets or creates the host for `player.Instance`.
- If a fight for `id` is already running, do nothing. If the stored task has completed (a previous
  fight ended), remove it and allow a fresh start. This makes repeated `Bind` calls (spawn,
  re-entry, hot reload) idempotent without blocking a new fight forever.
- Otherwise create `Fight`, store it, and start `fight.Run(host.Stop.Token)` **through the host**:
  the task is stored on the `Fight`/host, not discarded.
- A new form with a new `id` starts a new fight; the old fight exits through `Present()` because
  its actor is gone. Do not cancel the whole host on a form swap.
- A wrapper around `Run` removes the fight from the dictionary in `finally` when the loop ends, so
  the next `Begin` for the same `id` starts cleanly.
- `Stop()` / `CleanupOnUnload` cancels `host.Stop`, clears the dictionary and resets per-player
  portent state. Register it with the Game module lifetime, next to the other encounter cleanups.
  Do **not** cancel the host on a single player's `PlayerLeaving`: `Present()` ends the loop, and
  the instance may still be alive for another viewer. Cancelling there would make a later
  re-entry start on an already-cancelled token.

### 2. Cancellation

Thread the token through the loop:

- Change `Run()` to `Run(CancellationToken stopping)`.
- Add a local helper in `Fight`:
  ```
  Task Wait(double seconds) => AreaDelay(player, seconds, stopping);
  ```
- Replace the King's `await AreaDelay(player, x)` calls with `await Wait(x)`.
  This is mechanical; do not change the durations.
- Check `stopping.IsCancellationRequested` at the top of the `while (true)` and before long
  sub-scripts (`RunMaze`, phase three, ritual).
- `OperationCanceledException` is expected on unload/leave; catch it separately from the existing
  `IOException`/`ObjectDisposedException`/`InvalidOperationException` handler and return quietly.
- A cancelled fight must not send a final packet, damage a player or leave a buff behind; the
  existing cleanup paths still own buff removal.

### 3. Owner and viewer

- Keep the captured `player` as the script's owner in this stage. `Present()` already stops the
  fight when that player leaves; that is the current behavior.
- Do **not** silently rebind the loop to another player: every helper captures `player`, and a
  partial rebind would be worse than the known limitation.
- Record the limitation in the evidence: a co-op fight stops when the owning player leaves; a
  later plan can make the King area-owned like the Atlas fights.
- Boss bar and per-player effects already use `ShowBossLifeBar`/`ActivePlayers` where needed;
  audit one co-op run and fix only a concrete miss.

### 4. Ownership cleanup

After the King and all batches are delivered:

- Delete the four unused `IMonsterController` members (`OnDamaged`, `OnAddDied`, `OnPlayerLeft`,
  `Cleanup`) **or** wire each to a real caller with a test. Do not keep dead interface surface.
- Remove per-fight `Gate` fields left in migrated static encounters; the host pass is the owner.
- Remove `AreaTick` registrations for every migrated class. Grep the two registries and
  `GameModule` to prove only the out-of-scope hybrid bosses remain.
- Remove fire-and-forget starts for migrated fights. Keep `KingInMists`'s host-owned task and the
  executor-owned `AtlasBossFight` swings.
- Keep `LifePhaseGate`; do not delete it in this plan.
- Keep `BossEncounter`, `PhaseController` and `EncounterTimeline`; they are used by Gruthkul and
  the debug surface.
- Do not rename public `Game` members or change mod-visible signatures.
- Do not remove `MonsterControllers.For` from the ordinary planner: it is the exclusion that keeps
  scripted actors out of the reactive pass. Rename it only if a separate cleanup proves no behavior
  change.

## Work plan and commits

1. **`refactor(king): own the fight task`**
   - Add `FightHost`, idempotent `Begin`, stored task, cleanup registration.
   - No cancellation yet; the task is owned but still exits through `Present()`.
2. **`refactor(king): cancel the fight on unload and leave`**
   - Thread the token through `Wait`/`AreaDelay`; handle `OperationCanceledException`.
   - This is the risky mechanical commit; keep it separate.
3. **`test(king): reject a duplicate fight start`**
   - Unit-test the host start guard with a fake `Func<CancellationToken, Task>` if the store is
     factored enough; otherwise assert idempotence through the existing `Begin` path in a harness.
4. **`chore(actor-runtime): remove unused controller hooks and gates`**
   - Delete or wire the four hooks; remove leftover gates; grep the registries.
5. **`docs(actor-runtime): record the King and cleanup evidence`**

## Parity contract

- Intro length, invulnerability, overhead bar timing, barks and phase thresholds unchanged.
- Fetish spawning, ritual life percentages (92/73/55), maze, phase 3 and altar reveal unchanged.
- `Present()` remains the normal exit; cancellation is an additional exit, not a replacement.
- No duplicate controller line, no duplicate fight for one `id`, no duplicate form fight.
- Buffs, portent stacks and altar state are cleared on stop exactly as today.
- Lockstep sequences and packets unchanged.
- Hot reload cancels the old task before the new module starts a fight.

## Implementation record (Stage 5)

- **Contract decision:** the King stays on the `FightHost` from this doc; it is **not** the minimal
  `IEncounter` pilot. Per the hand-off below, Stage 6 keeps this lifecycle and does not force the King
  into the area table; it is recorded as the exception. The captured `player` remains the owner.
- **Host:** `KingInMists.Hosts` is a `RuleTable<InstanceState, FightHost>`. `Begin` gets or creates the
  host and calls `FightHost.TryStart(id, ...)`; one stored task per actor id, a live duplicate is
  rejected, a completed entry is replaced. A form swap (new `Boss3` id) starts its own fight while the
  old one exits through `Present()`. `FightHost.Run` observes the task: cancellation is quiet, any
  other fault is logged, and `finally` removes the entry.
- **Lifetime:** `KingInMists.CleanupOnUnload` is owned by the Game module lifetime next to the King's
  events. It calls `FightHost.Stop()` for every instance (cancel + clear) before `RuleTables.Empty`.
  The plan's separate host and cancellation commits landed as one lifecycle commit (`1130db912`):
  the stored task and the token that ends it are one ownership change.
- **Cancellation:** `Fight.Run(CancellationToken)` threads the token through a `Wait` helper. Every
  fight `AreaDelay` uses it (the altar `UseAltar` wait is a player action, not the fight). The loop
  checks the token at its top and before the maze hand-off. Cancellation is caught separately from the
  connection/area exceptions; `ResetOnStop` clears `KingGrace`, `RitualGrace`, `ScriptHeld`,
  `BusyUntil`, portent stacks and the intro/ritual buffs, so an unload mid-fight cannot leave the next
  load with a held or immune actor.
- **Wait registration:** `Game.AreaDelay` disposes its cancellation registration when the frame delay
  ends; a fight-long token would otherwise keep one registration per wait until the token is cancelled.
- **Cleanup:** the four unused `IMonsterController` members (`OnDamaged`, `OnAddDied`,
  `OnPlayerLeft`, `Cleanup`) are deleted. `Tick` remains only as the `BossEncounter` seam and is retired
  with the Stage 6 contract. No per-fight `Gate` remains in the migrated static encounters; the
  remaining `AreaTick` rows belong to the out-of-scope hybrid bosses and framework/league rules.

## Tests and evidence

Automated:

- `LockstepMonsterTests` stays green (King sequence helpers).
- AI suite and Gateway suite.
- One host-start idempotence test if the store can be tested without a live socket; otherwise the
  live duplicate-log check is the evidence.

Live, real client:

- Enter the Crux/AzmeriLeagueBoss area, trigger the fight:
  - intro, invulnerability, overhead bar, first barks;
  - all three fetishes and the ritual at 92/73/55;
  - maze transition at 50%;
  - phase 3, kill, altar reveal.
- Re-enter the area after a win and after leaving mid-fight: one controller line per fight, no
  stale task, no second fight for the same `id`.
- Co-op: second player joins; bar and effects; owner leaves and record the known stop behavior.
- Hot reload mid-fight: task cancels, no unobserved exception, re-entry starts cleanly.
- Logs: `controller: phase`, `phase 1 ends ... maze`, no `failed`/`UnobservedTaskException`.

## Research notes

- [Keep async methods alive](https://learn.microsoft.com/en-us/dotnet/standard/asynchronous-programming-patterns/keep-async-methods-alive)
  - the King loop is a long-lived task; store it, observe it, drain/cancel it.
- [Task cancellation](https://learn.microsoft.com/en-us/dotnet/standard/parallel-programming/task-cancellation)
  - cooperative token through every `AreaDelay`; cancel on unload, not on a single viewer's leave.
- [Assembly unloadability](https://learn.microsoft.com/en-us/dotnet/standard/assembly/unloadability)
  - a task or static reference from the module can prevent hot reload; the host must release both.
- [State](https://gameprogrammingpatterns.com/state.html) - keeping the authored script is valid;
  the plan unifies ownership, not the King's state model.

The annotated versions and limits are in [RESEARCH.md](RESEARCH.md#async-ownership-cancellation-and-shutdown).

## Rollback

- Revert the cancellation commit first if the loop stalls; the host-owned task commit is
  independent.
- Revert the host commit to restore `_ = new Fight(...).Run()` as the last resort.
- The cleanup commit is separate and can be reverted without touching behavior.
- No data or save migration.

## Risks and mitigations

| Risk | Mitigation |
|---|---|
| Missed `AreaDelay` call leaks on unload | Replace every call in `KingInMists` with `Wait`; grep for `AreaDelay(player` in the file |
| Cancellation changes fight timing | Token only aborts; durations unchanged; live parity |
| Duplicate fight on re-entry | Store per `(instance, id)` and check the running task |
| Form swap starts two fights | Old fight exits via `Present`; new `id` starts a new one; assert one controller line |
| Captured player leaves in co-op | Known limitation; recorded; not silently changed |
| Removing hooks breaks a mod | Hooks are internal `IMonsterController` members, not public mod API; verify `mod-compat` |
| Cleanup deletes a used seam | Grep for each symbol and run the full suite; keep `LifePhaseGate` and the model types |

## Hand-off to Stage 6

- If this stage introduces the minimal `IEncounter` for King, record the exact file/commit and use it
  as the pilot in [06](06-encounter-contract.md); do not migrate King twice.
- If King lands on the `FightHost` from this doc and is not an area-table encounter, keep that
  lifecycle and record the exception; Stage 6 does not force King into the area table.
- Keep the King task stored and cancelled regardless of which contract shape lands here.

## Cleanup exit criteria

- [x] No `_ =` start for a migrated fight; the King task is stored and cancelled.
- [x] Every fight `AreaDelay` in `KingInMists` takes the stop token (`UseAltar` is a player action).
- [x] One fight per `(instance, id)`; duplicate `Begin` is a no-op.
- [x] Unused `IMonsterController` hooks are deleted or have a real caller and test.
- [x] No leftover per-fight `Gate` in migrated static encounters.
- [x] `AreaTick` rows are only the out-of-scope hybrid bosses.
- [x] `mod-compat` 9 published mods, 0 missing server references.
- [x] Full live King run recorded.
- [x] [PLAN.md](PLAN.md) stage status updated.

## Evidence

Stage 5, 2026-12-04, branch `refactor/actor-runtime-stage-1`. Commits: `1130db912`
(host + cancellation + the `AreaDelay` registration fix + the host tests), `10af62e5c` (hook removal).

Automated:

- Solution build, Debug and Release: 0 warnings, 0 errors.
- Full Gateway on the Stage 5 tree: **1469 passed, 1 skipped, 0 failed** (1470 total); Data 47/47,
  Core 568/568.
- `KingFightHostTests` (2 facts): a live entry rejects a second start for the same actor and a finished
  one is replaced; `Stop` cancels the stored task, observes it, and clears the host.
- `mod-compat`: 9 published mods, 0 missing server references.

Live solo, real client (session `king`, GruthkulTest, level 90, god mode, `Game_KING_BASIC=0`):

- One `controller: phase 1, BasicOnly=False, AI=True` line for the humanoid; intro barks
  (`Mharu an koriak!`, `Protect the ritual!`), then phase-1 spell projectiles, Vine Cascade,
  effigy and the dash/strafe movement.
- A dev-stat hit crossed the life gates in one blow, so the maze branch won before `PhaseOne` ran a
  ritual: `phase 1 ends at 49% life: maze`, maze (672,764) -> (902,374), husk set to 25%
  (`11403683/45614733`), `becomes a treant`, one `controller: phase 3` for the new actor, then
  Treant Slam, Bug Bomb, Bugrend, Punishment, effigy and default attacks.
- The treant died to one hit (`hit for 92768946, life 0/26608512 (dies)`), the humanoid removal packet
  preceded it, and `Reveal the Unlight Altar after the King in the Mists dies` created the altar.
  The 92/73/55 rituals were not re-run by this one-hit path (they were live-verified on 2026-11-07);
  the ritual code is unchanged.
- Re-entry after the win: no new controller line, no stale task.
- Leave mid-fight (`/goto 1_1_town`): the owner's fight stopped at its last action
  (`0x8000012`, 18:47:39) and the kept instance had no controller line or actions after re-entry.
  A fresh `/spawn_mob` then started `0x800001a` cleanly (intro, then phase 1).
- Hot reload mid-fight (module build while the fight ran): `[modules] unloaded Game` at 18:45:05 and
  `loaded Game` at 18:45:08; the cancelled act (`0x800000e`) made no action after 18:45:02, no
  `failed`/unobserved-task line appeared, and a post-reload spawn started `0x8000012` with one
  controller line.

Co-op attempt: the party formed (`Party bonus (2 players)`, party 257), but the second player's
`/goto AzmeriLeagueBoss` created its own instance rather than joining the first player's, so the
shared-instance owner-leave check was not reachable through `/goto` (the same private-arena
limitation as `MapWorldsShapersRealm`). Each instance ran exactly one controller, which is the
isolation the host must keep; the captured-owner limitation below still stands.

## References

- [PLAN.md](PLAN.md), [00-context.md](00-context.md), [04](04-static-encounter-batches.md)
- [06-encounter-contract.md](06-encounter-contract.md)
- [07-final-validation.md](07-final-validation.md)
- `Modules/Core/Game/Monster/KingInMists.cs`
- `Modules/Core/Game/Monster/MonsterControllers.cs`
- `Modules/Core/Game/Player/PlayerTimers.cs`
- `Modules/Core/Game/Monster/MonsterAiSystem.cs`
- [game/king-in-the-mists.md](../../game/king-in-the-mists.md)
- [dev/live-testing.md](../../dev/live-testing.md)
