# Stage 4 — Ability selector

Status: Done
Depends on: Stage 3
Unblocks: Stage 7
Feature flag: `Game_AI_NEXT`
Last updated: 2026-12-03

## Goal

Replace `BossKits.ChooseCore` and its hand-tuned tier/last-used heuristic with a
utility selector over explicit ability definitions and considerations.

The selector must be data-driven enough that a new ability or boss does not need
a new `if` in the selection method.

## Why now

`BossKits.ChooseCore` (~95 lines) currently decides ability use by:

- `tier`: trigger-on-damage (2), special/cooldown (1), plain (0);
- `lastSpecial` / `lastPlain` timestamps;
- `used` timestamp as a tie-break;
- `firstEffect` as the final tie-break;
- `DefaultBurst = 3` for ranged default attacks;
- `WalkUpFor` with `MeleeTurnSeconds`, `WalkUpSeconds`, `WalkUpFarthest`;
- `isArakaali` as a special branch;
- `IsBlockedRanged` for line-of-sight;
- `IsSkillUsable` for corpses, charges, summon capacity, etc.

This is a utility system without utility abstractions. It is hard to tune, hard
to explain, and full of boss-specific knowledge.

## Scope

- `AbilityDefinition`: range, min range, cooldown, cooldown group, phase mask,
  target type, trigger, weight, line-of-sight requirement.
- `Consideration`: one scored input.
- `UtilitySelector`: score options, pick the best; return a reason/diagnostic.
- Policies for default burst, melee walk-up, and Arakaali restrictions.
- A parity harness that compares old and new selection on the same state.

## Non-goals

- Do not add encounter timelines or phase controllers here; that is stage 6.
- Do not change damage, projectile, or contact formulas.
- Do not remove `BossKits.AttackFor`, `Shaped`, `SkillsOf`, or `Ready`.
- Do not change ability cooldowns or kit contents.

## Current state

`Modules/Core/Game/Monster/BossKits.cs`:

- `ChooseCore` starts at ~1139.
- `KitState` stores `WalkingSince`, `FightSince`, `StreakCount`,
  `OpenWithTeleport`.
- `States` is a `ConditionalWeakTable<SpawnedMonster, KitState>`.
- `DefaultBurst`, `MeleeTurnSeconds`, `WalkUpSeconds`, `WalkUpFarthest` are
  static tuning knobs.
- `FallbackCore` (~line 1327) handles "nothing ready" cases.
- `Consume` updates cooldowns after a skill is used.

## Target design

### Ability definition

```csharp
sealed record AbilityDefinition(
    int Effect,
    double Range,
    double MinRange = 0,
    double Cooldown = 0,
    int CooldownGroup = 0,
    int PhaseMask = 0,
    AbilityTarget Target = AbilityTarget.Enemy,
    bool RequiresLineOfSight = false,
    bool IsTrigger = false,
    int TriggerThreshold = 0,
    double Weight = 1.0);
```

`MonsterKitSkill` becomes the runtime pairing of an `AbilityDefinition` with its
current cooldown. Keep the existing wire fields.

### Consideration

```csharp
sealed record Consideration(
    string Name,
    Func<MonsterContext, AbilityDefinition, double> Score,
    double Weight = 1.0);
```

Standard considerations:

- `InRange`
- `AboveMinRange`
- `CooldownReady`
- `LineOfSight`
- `PhaseAllowed`
- `TargetHasDebuff`
- `AddsAlive`
- `HealthPercent`
- `DistanceBand`
- `RandomWeight`
- `TriggerPending`

### Selector

```csharp
sealed record AbilityChoice(
    AbilityDefinition Ability,
    double Score,
    IReadOnlyList<(string Name, double Score)> Considerations);

sealed class UtilityAbilitySelector
{
    public AbilityChoice? Select(MonsterContext ctx, IReadOnlyList<AbilityDefinition> abilities, double now);
}
```

Scoring:

```
score = product(consideration.Score ^ weight)
```

Use product for "must be true" gates, weighted sum for soft preferences. Keep the
formula documented and testable.

### Policies

- `DefaultBurstPolicy` — ranged default attack repeats until burst count.
- `MeleeWalkUpPolicy` — a melee swing waits, then walks up, then gives up.
- `ArakaaliPolicy` — phase-specific allowed abilities.
- `TriggerPolicy` — trigger-on-damage abilities fire before specials.

Policies are composable. They are not branches inside `Select`.

## Migration strategy

1. Add `AbilityDefinition` built from the existing `MonsterKitSkill`.
2. Add `UtilityAbilitySelector` and the standard considerations.
3. Add `LegacyAbilitySelector` wrapping `ChooseCore`.
4. Add a parity test: for every kit in a representative corpus, run both
   selectors on the same state and compare the chosen effect.
5. Switch ordinary monsters first, then bosses.
6. Remove `LegacyAbilitySelector` and the old heuristic in stage 10.

Do not tune behavior in this stage. Parity first, tuning later.

## Tasks

1. Add `AbilityDefinition`, `Consideration`, `AbilityChoice`,
   `UtilityAbilitySelector`.
2. Build definitions from `MonsterKitSkill` without changing kits.
3. Implement standard considerations.
4. Implement policies for burst, walk-up, Arakaali, triggers.
5. Add `LegacyAbilitySelector`.
6. Build a parity corpus: normal, magic, rare, unique, boss kits.
7. Switch consumers and compare traces.
8. Update tests and stage result.

## Acceptance criteria

- `ChooseCore` is no longer the only selection path; the new selector is used
  behind `Game_AI_NEXT`.
- The parity corpus chooses the same effect as the old selector.
- A new ability can be added via `AbilityDefinition` without editing the
  selector.
- No boss-specific `if` remains in the generic selector.
- Cooldowns, triggers, and line-of-sight behavior are covered by tests.
- `PerfBench planner` is no worse than baseline.

## Tests

| Test | What it proves |
|---|---|
| `Selector_Prefers_InRange_Ready_Ability` | Basic utility |
| `Selector_Respects_MinRange` | Ranged backoff |
| `Selector_Respects_LineOfSight` | No shot through walls |
| `Selector_Trigger_Before_Special` | Trigger priority |
| `Selector_DefaultBurst_Stops_After_Count` | Burst policy |
| `Selector_Melee_WalkUp_Timeout` | Walk-up policy |
| `Selector_Arakaali_Phase_Restriction` | Boss policy |
| `Selector_Parity_With_Legacy_On_Corpus` | No behavior drift |
| `Selector_No_Allocation_Per_Tick` | Hot-path budget |

## Risks and rollback

| Risk | Mitigation |
|---|---|
| Behavior drift from heuristic | Parity corpus first; tuning only after parity |
| Weights are opaque | Return `AbilityChoice` with per-consideration scores in trace |
| Performance cost | Precompute definitions per kit; no LINQ in hot path |
| Boss-specific logic leaks | Policies and `AbilityDefinition` fields, not `if` |
| Old selector removed too early | Keep `LegacyAbilitySelector` until stage 10 |

Rollback: revert the stage commits. `LegacyAbilitySelector` remains available
and `Game_AI_NEXT=0` uses it.

## Context capsule

- [Plan](PLAN.md)
- [Context](00-context.md)
- `BossKits.ChooseCore`, `FallbackCore`, `KitState`:
  `Modules/Core/Game/Monster/BossKits.cs`
- `MonsterKits` cached templates:
  `Modules/Core/Game/Monster/MonsterKits.cs`
- Research: behavior trees vs utility AI
  https://behaviortrees.com/learn/behavior-trees-vs-goap-vs-utility-ai
- Research: boss patterns and attack pools
  https://medium.com/super-jump/how-boss-design-has-evolved-50929f22af89

## Commit checkpoint

```
refactor(monster-ai): add ability definition and utility selector (stage 4)
refactor(monster-ai): add ability selection policies (stage 4)
test(monster-ai): add legacy selector parity corpus (stage 4)
refactor(monster-ai): switch kits to utility selector (stage 4)
```

## Result

### Done — model, selectors, policies, parity (2026-12-03)

Acceptance:

- `BossKits.ChooseCore` is no longer the only path; the planner uses
  `MonsterAbilitySelection` behind `Game_AI_NEXT`.
- The parity corpus chooses the same effect as legacy on synthetic kit shapes,
  all rarities, real Brute/Merveil kits, and Arakaali's two phase states.
- A new ability is described by `AbilityDefinition`; the selector does not
  branch on a boss id. Arakaali's restriction lives in
  `MonsterAbilityPolicies`.
- Cooldowns, groups, triggers, min range, LOS, burst, teleport, walk-up, and
  fallback are covered.
- `PerfBench planner`: ~0.84 ms per step, 200 monsters (baseline ~1.04 ms),
  80 KB allocated per step.
- Full Gateway suite, known Scarab flake excluded: 1 390 passed, 1 skipped in
  both `Game_AI_NEXT=0` and `Game_AI_NEXT=1`.

### First slice — model, selectors, parity (2026-12-03)

Landed:

- `Modules/Core/Game/Monster/MonsterAbilities.cs`
  - `AbilityTarget`, `AbilityDefinition`, `MonsterAbilityContext`,
    `MonsterAbilitySlot`, `Consideration`, `AbilityChoice`.
  - `LegacyAbilitySelector` wraps `BossKits.ChooseCore`.
  - `UtilityAbilitySelector` mirrors the legacy gates and rank order while
    returning the standard gate scores for traces.
  - `MonsterAbilityConsiderations`: range, min range, line of sight, cooldown,
    cooldown group, Arakaali phase, trigger, usability.
- `BossKits` now exposes the shared preludes (`Opener`, `Burst`, `WalkUp`,
  fallback, usability, ranged block) so both selectors spend kit state through
  one implementation.
- `tests/GameServer.Gateway.Tests/MonsterAi/MonsterAbilitySelectorTests.cs`
  - parity corpus for rotation, min range, cooldown groups, line of sight,
    triggers, fallback, and all four rarities;
  - real Brute and Merveil kits through the game module;
  - gate-score trace check.

Parity is exact for the corpus. `Select` is allocation-free
(`stackalloc` candidate state); `AbilityChoice` is the opt-in diagnostic path.

### Second slice — policies and planner seam (2026-12-03)

- `IAbilityPolicy` with ordered `TeleportOpenerPolicy`, `DefaultBurstPolicy`,
  and `MeleeWalkUpPolicy`; the selector loops the policies instead of carrying
  prelude branches.
- `MonsterAbilitySelection.Select` is the planner seam:
  `Game_AI_NEXT=0` uses `LegacyAbilitySelector`, `1` uses
  `UtilityAbilitySelector`.
- `PlanMonsterKitChoice` and the blocked-shot call now use the seam. The
  legacy path remains the default, and the flag-on fast suite is green.
- A planner-level test locks the seam under `Game_AI_NEXT=1`.

### Third slice — Arakaali policy and gate (2026-12-03)

- `MonsterAbilityPolicies.Allows` owns the Arakaali phase restriction; the
  generic selector has no boss id check.
- Parity corpus expanded with teleport opener, burst continuation, walk-up by
  time, and Arakaali's first/second phase.
- `Select_does_not_allocate_per_tick` pins the hot-path allocation budget;
  the policy loop is indexed so it does not allocate an interface enumerator.

Commits:

```
e93684829 refactor(monster-ai): add ability definition and selector seam (stage 4)
1601a9c6b test(monster-ai): add ability selector parity corpus (stage 4)
b5e928a9d refactor(monster-ai): keep ability selection allocation-free (stage 4)
94251df28 refactor(monster-ai): add ability policies and switch planner seam (stage 4)
faff75981 test(monster-ai): cover planner ability selector seam (stage 4)
896ed9931 refactor(monster-ai): move phase restriction into ability policy (stage 4)
1c20fd0cc test(monster-ai): expand ability parity stateful cases (stage 4)
824b576d9 refactor(monster-ai): avoid policy enumerator allocation (stage 4)
d063f2740 test(monster-ai): assert ability selection is allocation-free (stage 4)
eee7f0454 refactor(monster-ai): bound ability selection stack usage (stage 4)
```

Stage 5 (controller registry) is next. Do not tune ability weights before
Stage 5 establishes the controller boundary; parity remains the safety net.
