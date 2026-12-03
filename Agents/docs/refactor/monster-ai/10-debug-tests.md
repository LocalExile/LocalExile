# Stage 9 — Debug tooling and deterministic tests

Status: Planned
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

_To be filled when the stage is complete._
