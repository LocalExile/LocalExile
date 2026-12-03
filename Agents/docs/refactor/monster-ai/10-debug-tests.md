# Stage 9 — Debug tooling and deterministic tests

Status: Done (Core API + tests; the `/ai` command in `gm-commands` is deferred to a LocalExile-Mods PR)
Depends on: Stage 7
Unblocks: Stage 10
Feature flag: `Game_AI_TRACE` / `Game_AI_INSPECT` (off by default)
Last updated: 2026-12-03

## Goal

Make AI behavior observable and reproducible:

- inspect a monster's state, target, phase, cooldowns, current action, and next
  think;
- trace decisions and timeline events;
- replay a historical bug deterministically;
- run parity tests across lockstep and predictive.

## Why now

After stage 7 the scheduler and intents are stable. Debug tooling can build on
them without chasing moving code.

Current debugging is `ServerTrace.Ai` plus `Console.WriteLine`. There is no way
to ask "why did this monster choose this ability?" or "what is the next timeline
event?" without reading the source and the live log.

Industry examples:

- GameServerFramework has a behavior-tree debug viewer.
- Sapphire has an encounter timeline editor.
- We do not need a full editor; an inspect/trace API and a dev command are
  enough.

## Scope

- `MonsterAiSnapshot` query API in the Game module.
- `MonsterAiTrace` ring buffer, off by default.
- Timeline view: next N events and their conditions.
- Ability score breakdown for utility selection.
- Dev chat command `/ai ...` in the `gm-commands` mod, not in Core.
- Replay harness for golden traces.
- One historical bug reproduced by a test.

## Non-goals

- Do not add a graphical editor.
- Do not put dev commands in `Core/Player/Commands`; dev tools are mods.
- Do not keep tracing on in production.
- Do not expose internal state to mods unless a mod genuinely needs it.
- Do not rewrite the test suite.

## Current state

- `ServerTrace.Ai` gate and `Console.WriteLine` in AI/boss code.
- `MonsterAiPlan`/`MonsterAiOrders` logs.
- Characterization tests from stage 0.
- `PerfBench` for timing.

## Target design

### Snapshot

```csharp
sealed record MonsterAiSnapshot(
    uint Id,
    string Variety,
    MonsterState State,
    uint? TargetId,
    TargetReason TargetReason,
    int Phase,
    string? CurrentEffect,
    MonsterActionPhase? ActionPhase,
    double NextThinkAt,
    IReadOnlyDictionary<int, double> Cooldowns,
    IReadOnlyList<TimelineEventView> NextEvents);

static MonsterAiSnapshot? Snapshot(Player player, uint monsterId);
```

### Trace

```csharp
sealed record MonsterAiTraceEvent(
    double At,
    uint MonsterId,
    string Kind,       // "target", "state", "ability", "intent", "contact", "phase"
    string Detail);

static IDisposable Trace(Player player, uint monsterId, int capacity = 256);
static IReadOnlyList<MonsterAiTraceEvent> TraceOf(Player player, uint monsterId);
```

Rules:

- Disabled by default; zero allocation on the hot path when off.
- Ring buffer per monster/area, bounded.
- Trace events are structured, not formatted strings, so tests can assert.

### Ability score breakdown

`AbilityChoice` already carries per-consideration scores (stage 4). Add it to the
trace and snapshot:

```
Melee: 0.82 (InRange 1.0, Cooldown 1.0, LOS 1.0, Phase 1.0, Weight 0.95)
Fireball: 0.41 (InRange 1.0, Cooldown 0.0, ...)
```

### Dev command

Put it in the `gm-commands` mod:

```
/ai inspect <monsterId>
/ai trace <monsterId> [on|off]
/ai timeline <monsterId>
/ai scores <monsterId>
/ai replay <traceName>
```

Core exposes `Snapshot`/`Trace`/`Replay` as internal/public APIs; the mod formats
them.

### Replay

- A replay is a seeded scenario plus a recorded input/decision trace.
- Run it through `MonsterAiHarness` (stage 0).
- Assert final state and packet sequence.
- Use it for at least one historical bug: lost swing, target flip, or phase
  stuck.

## Tasks

1. Add `MonsterAiSnapshot` and `Snapshot`.
2. Add `MonsterAiTrace` ring buffer and `Trace`.
3. Add timeline view and ability score breakdown.
4. Add `/ai` commands to `gm-commands`.
5. Add replay harness and one historical regression.
6. Add tests for snapshot/trace off/on.
7. Document commands in the mod docs.
8. Update the stage result and commit.

## Acceptance criteria

- `Snapshot` answers state, target, phase, action, cooldowns, next events.
- Trace is off by default and has no measurable hot-path cost when off.
- `/ai` commands work from the `gm-commands` mod.
- One historical AI bug is reproduced by a deterministic test.
- Trace/replay is documented for the next contributor.

## Tests

| Test | What it proves |
|---|---|
| `Snapshot_Reports_State_And_Action` | Inspection |
| `Snapshot_Reports_Phase_And_Next_Events` | Timeline view |
| `Trace_Off_Has_No_Allocation` | Hot-path budget |
| `Trace_On_Records_Target_And_Ability` | Trace content |
| `Replay_Lost_Swing_Reproduces` | Historical bug |
| `Replay_Target_Flip_Reproduces` | Historical bug |
| `Command_Is_In_GmCommands_Mod` | Repo rule |

## Risks and rollback

| Risk | Mitigation |
|---|---|
| Trace overhead | Off by default; bounded ring; allocation test |
| Dev command leaks into Core | Put it in `gm-commands`; Core only exposes query API |
| Snapshot exposes too much | Read-only record; no mutable references |
| Replay brittle | Fixed clock/RNG; assert decisions, not logs |
| Log volume | Per-monster opt-in; bounded capacity |

Rollback: revert the stage commits. Tracing is off by default, so production
behavior is unchanged.

## Context capsule

- [Plan](PLAN.md)
- [Context](00-context.md)
- [Modding rules](../../dev/modding.md) — dev commands are mods
- [Live testing](../../dev/live-testing.md)
- `gm-commands` mod: `Mods/` (LocalExile-Mods)
- GameServerFramework BT debug viewer:
  https://github.com/devforgood/GameServerFramework
- Sapphire timeline editor:
  https://github.com/SapphireServer/Sapphire/pull/997

## Commit checkpoint

```
feat(monster-ai): add AI snapshot and trace API (stage 9)
feat(monster-ai): add timeline and ability score views (stage 9)
feat(gm-commands): add /ai inspect and trace commands (stage 9)
test(monster-ai): add replay regression for a historical bug (stage 9)
```

## Result

### Snapshot, trace, timeline, replay (2026-12-03/04)

Landed in the Game module:

- `MonsterAiSnapshot` and `Game.Snapshot(Player, monsterId)` (plus an internal
  `now` overload for deterministic tests). It answers id, variety, derived
  state, target and target reason (decoy/taunt/nearest), phase, current effect
  (`0x…` skill id), brain action phase, next think, a copy of the cooldowns, and
  the next three encounter events.
- State is derived from the live fields when the brain mirror is older than the
  frame's swing: `Dead`, `Flee`, `Return`, `Windup`/`Recover`, `Alert`/`Chase`,
  then the brain's `Idle`. This matters because the planner observes the brain
  at the target phase, before it orders a swing.
- `MonsterAiTimelines` keeps a controller's `EncounterTimeline` and
  `PhaseController` per body. `BossEncounter.Bind` registers them; a monster
  without a timeline reports no next events. `Snapshot` reads
  `EncounterTimeline.DescribeNext`.
- `MonsterAiTrace`: per-player, per-monster bounded ring (256 by default),
  `Trace(player, id)` / `Of(player, id)` / `Record`, `Enabled` as one static
  read. Off, `Record` returns before any lookup or string formatting; the fast
  test measures zero allocation over 1,000 calls. On, it records `target`
  (`ChangeTarget`), `state` (the observation mirror), and `ability`
  (`UtilityAbilitySelector.Choose`, with its per-consideration scores), without
  running the selector twice: the diagnostic `Choose` is the only evaluation
  while tracing.
- `Trace` is bounded and newest-first snapshotting preserves insertion order.
  Disposing removes the ring and, when it was the last, the player's registry;
  the active count drives `Enabled`.
- `MonsterAiDebugTests`: snapshot fields, timeline next events, trace off
  allocation, trace content (target/state/ability), ring bound, and a
  deterministic replay of the historical stale-swing cancellation (a swing
  ordered while the player leaves reach inside `SwingOrderSeconds` is cancelled
  and the next plan chases). The replay asserts decisions, not log text.

#### Executor race found by the stage gate

The first full-suite run after the debug API failed once in
`IntentExecutorTests`, and passed alone. The cause was real: `PendingTasks`
enumerated the `pending` dictionary while a completing task removed its entry
on another thread. `IntentExecutor` now guards `active`/`pending` with one lock;
the synchronous-completion path is still handled by entry identity (the lock is
reentrant). The full suite is green twice after the fix.

#### Live check and the deferred `/ai` command

A local script mod (`Mods/Binaries/ai-debug/`, gitignored, not committed)
loaded against the live client and exercised the public API:

```text
/aidebug inspect 0x8000002
0x8000002 Metadata/Monsters/Zombies/ZombieBite: Windup target=0x20000002
(nearest) phase=0 effect=0x3188 action=- nextThink=313.731s cooldowns=0

/aidebug trace 0x8000002 on
tracing 0x8000002; trace active=True
/aidebug events 0x8000002
318.285s state: Recover target=0x20000002
318.318s state: Recover target=0x20000002
...
```

The official `/ai` command belongs in `gm-commands` (LocalExile-Mods). Two
facts block it here:

- `/ai` is already a `gm-commands` command ("Monster AI is on."), so the new
  verbs must extend that command or use a distinct name such as `/ai_debug`.
- The LocalExile-Mods checkout is on `feat/maven-beams` with unrelated
  uncommitted changes (`GmCommands.cs`, `GmCommandsMod.cs`, `README.md`,
  `mod.json`, `MavenBeams.cs`). Touching it would mix another author's work, so
  the mod-side command is a separate PR after that branch settles. The Core API
  and the local `/aidebug` smoke are the proof.

The character died during the first live attempt (the area pass correctly stops
for a dead player, `PlayerLife == 0`, so the trace was empty). A later logout
crashed the client inside `chatcomplete`'s `NativeSuggest.dll` (`0xc0000005`);
the Gateway had already seen a clean `0x0026` and logged no AI failure.

Tests and suites:

- fast set **134/134** with `Game_AI_NEXT=0` and with
  `Game_AI_NEXT=1 Game_AI_LOD=1`;
- full Gateway suite **1 454 passed, 1 skipped** in both modes (known Scarab
  flake excluded);
- build 0 errors, 0 warnings.

Commits:

```
45f11cb72 feat(monster-ai): add AI snapshot and trace API (stage 9)
a62d4051d test(monster-ai): cover snapshot trace and stale-swing replay (stage 9)
9113e77af fix(monster-ai): guard executor task bookkeeping (stage 9)
```

