# Stage 2 — Perception and target selection

Status: In progress
Depends on: Stage 1
Unblocks: Stage 3
Feature flag: `Game_AI_NEXT`
Last updated: 2026-12-03

## Goal

Put all "what does the monster know, and who is it trying to hit?" logic in one
place. Replace inline nearest-target code and the large `MonsterTargetsLocked`
method with explicit perception and selector policies.

## Why now

Target choice is currently spread across:

- `SharedMonsters.MonsterTargetsLocked` — a 100+ line method that handles
  target priority, taunt, decoy, companion, and golem minions.
- Boss controllers — each calls `CampaignBossHelpers.NearestLivingTarget` or
  `Present.Where(...).MinBy(...)` directly.
- `PlanMonsterAi` — computes distance and calls `MonsterTargetsLocked`.
- `DecoyTarget`, `TemporaryAllyDriverLocked`, and `GolemEnemyOrderLocked` add
  more target rules.

There is no `Perception`, no `ITargetSelector`, and almost no threat model
(`threat` appears 6 times in `Monster/*.cs`; `aggro` appears 162 times). This is
fine for PoE-like nearest-target behavior, but it is not fine that every boss
reimplements it.

## Scope

- `MonsterPerception`: visible players, line of sight, aggro radius, last known
  position, "can see" and "can hear" hooks.
- `ITargetSelector` and policies: nearest, taunt, decoy, lowest life, highest
  threat, scripted.
- `TargetSelection` result with target, distance, reason.
- Move `MonsterTargetsLocked` priorities into selectors, preserving behavior.
- Migrate boss `NearestLivingTarget` calls to selectors.
- Optional `ThreatTable` for group encounters. Not required for PoE parity.

## Non-goals

- Do not change aggro/leash ranges or PoE accuracy.
- Do not add stealth, hearing, or threat to every monster by default.
- Do not change group loot, experience, or ownership.
- Do not rewrite `SharedMonsters` in this stage; it can keep the player-ownership
  wrapper and delegate the policy.

## Current state

`Modules/Core/Game/Monster/SharedMonsters.cs`:

- `MonsterTargetsLocked` chooses which player's connection acts for a monster.
- It checks taunt, decoy, companion, golem minions, `TargetMargin`, grace,
  town, dead targets, and leash range.
- It resets `LastTarget`, `SwingGeneration`, and `ActionGeneration` when the
  target changes.

Boss files call `CampaignBossHelpers.NearestLivingTarget` or
`Present.Where(p => p.PlayerLife > 0).MinBy(...)` inline.

`Modules/Core/Game/Monster/Monsters.cs` computes `d` and calls
`MonsterTargetsLocked` in `PlanMonsterAi`.

## Target design

### Perception

```csharp
sealed class MonsterPerception
{
    public IReadOnlyList<Player> Visible { get; }
    public Player? CurrentTarget { get; }
    public Cell LastKnownTarget { get; }
    public double LastSeenAt { get; }

    public bool CanSee(Player player);
    public bool CanHear(Player player);
    public void Update(MonsterBrain brain, AreaView view, double now);
}
```

Start with radius + line of sight. Add hearing only for bosses that need it.

### Selector

```csharp
enum TargetReason { Nearest, Taunt, Decoy, LowestLife, HighestThreat, Scripted }

readonly record struct TargetSelection(
    Player? Target,
    double Distance,
    TargetReason Reason);

interface ITargetSelector
{
    TargetSelection Select(MonsterContext ctx);
}
```

Policies:

- `NearestSelector` — default.
- `TauntSelector` — taunt/decoy overrides.
- `CompanionSelector` — companion/minion targeting.
- `LowestLifeSelector` — boss-specific.
- `HighestThreatSelector` — optional, group bosses.
- `ScriptedSelector` — controller chooses explicitly.

Composition:

```csharp
sealed class CompositeSelector(params ITargetSelector[] selectors) : ITargetSelector
{
    public TargetSelection Select(MonsterContext ctx)
    {
        foreach (var selector in selectors)
        {
            var result = selector.Select(ctx);
            if (result.Target is not null) return result;
        }
        return new(null, double.PositiveInfinity, TargetReason.Nearest);
    }
}
```

Default composition for ordinary monsters:

```
Scripted? -> Taunt/Decoy -> Companion/Minion -> Nearest
```

### Threat

Keep it optional:

```csharp
sealed class ThreatTable
{
    public void Add(Player player, double amount);
    public Player? Highest(double now);
    public void Decay(double now);
}
```

PoE does not need WoW-style threat, but group bosses may want a stable target
instead of nearest. Do not enable it globally.

## Tasks

1. Add `MonsterPerception`, `MonsterContext`, `TargetSelection`,
   `ITargetSelector`.
2. Implement `NearestSelector` and wrap the current `MonsterTargetsLocked`
   behavior behind a `LegacyTargetSelector` first.
3. Add `TauntSelector`, `DecoySelector`, `CompanionSelector`.
4. Add `CompositeSelector` with the default order.
5. Migrate `PlanMonsterAi` to call the selector.
6. Migrate `AtlasBossFight` subclasses to `ScriptedSelector`/`NearestSelector`.
7. Migrate the remaining boss `NearestLivingTarget` calls.
8. Add tests for multi-player, taunt, decoy, companion, and target flip.
9. Update the stage result and commit.

## Acceptance criteria

- One place chooses the target for ordinary monsters.
- Bosses no longer call `NearestLivingTarget` directly.
- Multi-player target ownership matches current behavior within
  `TargetMargin`.
- A target change still resets the action generation exactly once.
- No aggro/leash range changes.
- Characterization tests pass.

## Tests

| Test | What it proves |
|---|---|
| `Selector_Nearest_Ignores_Dead_And_Grace` | Default safety |
| `Selector_Taunt_Beats_Nearest` | Taunt priority |
| `Selector_Decoy_Beats_Taunt` | Decoy priority |
| `Selector_Companion_Beats_Player_When_Closer` | Minion priority |
| `Selector_Does_Not_Flip_Within_TargetMargin` | Stable target |
| `Selector_TargetChange_Resets_Action_Once` | No double reset |
| `Selector_Scripted_Overrides_All` | Boss control |
| `Threat_Highest_Stable` | Optional group boss |

## Progress (2026-12-03)

Landed:

- `Modules/Core/Game/Monster/MonsterTargeting.cs`
  - `MonsterTargetContext` and `ITargetSelector`;
  - `LegacyTargetSelector`, a verbatim extraction of the old
    `MonsterTargetsLocked` body;
  - `NearestTargetSelector` with the existing `TargetMargin` incumbent rule.
- `Modules/Core/Game/Monster/MonsterPerception.cs`
  - liveness, instance, reach, and layout sight-line queries;
  - `CanSee` and `Visible`.
- `MonsterTargetsLocked` now delegates to `LegacyTargetSelector`. Behavior is
  unchanged; the full suite proves the extraction.
- `TargetMargin` is `internal` so the new selector can use the same constant.
- `DecoyTargetSelector`, `TauntTargetSelector`, and `CompositeTargetSelector`
  exist but are not wired into the live path.
- `MonsterTargetingTests` — 7/7: perception in/out of reach, closed sight line,
  nearest in reach, nearest out of reach, no flip inside the margin, taunt out of
  reach, decoy absent.

Known test issue:

- The full Gateway suite passed at 1 367/0/1 after the perception slice.
- Later full runs hit the pre-existing `ScarabEncounterTests` flake
  (`AttackSpeedPlusPct` 35 vs 20). It also fails with the new AI test classes
  excluded and passes when run alone, so it is not caused by stage 2. Do not
  mask it; record it when finalizing the stage.
- The rest of the suite, with only that one test excluded, is green:
  1 368 passed, 1 skipped.

Remaining:

- `CompanionSelector`/`GolemSelector` and the companion/minion priorities that
  the legacy rule still owns.
- Wire the full composite behind `Game_AI_NEXT`; keep `LegacyTargetSelector` as
  the default until parity tests pass.
- Migrate boss `NearestLivingTarget` calls to the selector.
- Add multi-player parity tests and the target-change reset test.
- Remove `LegacyTargetSelector` in stage 10.

## Risks and rollback

| Risk | Mitigation |
|---|---|
| Multi-player ownership changes | Keep `MonsterTargetsLocked` as a wrapper until parity tests pass |
| Target flapping | Preserve `TargetMargin` and incumbent priority |
| Boss scripts expect nearest | Give each boss an explicit selector; migrate one at a time |
| Action reset happens twice | Single `SetTarget` path with one generation bump |
| Threat changes PoE behavior | Default off; opt-in per encounter |

Rollback: revert the stage commits. The `LegacyTargetSelector` keeps the old
path available until the end of the stage.

## Context capsule

- [Plan](PLAN.md)
- [Context](00-context.md)
- `MonsterTargetsLocked`: `Modules/Core/Game/Monster/SharedMonsters.cs`
- `NearestLivingTarget`: `Modules/Core/Game/Monster/CampaignBossHelpers.cs`
- `PlanMonsterAi`: `Modules/Core/Game/Monster/Monsters.cs`
- Research: AI perception and tactical analysis in *The Division*
  https://aiandgames.com/the-division2
- Research: server AI and interest management
  https://sourcegame.net/forum/article/37-game-server-tick-architecture-fixed-update-loops-lag-compensation-interest-management-and-perform

## Commit checkpoint

Landed:

```
d801b3ea4 refactor(monster-ai): extract legacy target selector (stage 2)
41ec49ae7 refactor(monster-ai): add perception and nearest target selector (stage 2)
7a22cc26e test(monster-ai): add perception and nearest selector tests (stage 2)
1683c4ef4 refactor(monster-ai): add taunt and decoy target selectors (stage 2)
a6489d3eb test(monster-ai): add taunt and decoy selector tests (stage 2)
```

Planned for the rest of the stage:

```
refactor(monster-ai): add taunt and decoy selectors (stage 2)
refactor(monster-ai): add composite target selector (stage 2)
refactor(monster-ai): wire default target selector behind flag (stage 2)
refactor(monster-ai): migrate boss target selection (stage 2)
test(monster-ai): add multi-player target parity tests (stage 2)
```

## Result

In progress. The legacy rule is extracted, perception and nearest/taunt/decoy
selectors exist, and the live behavior is still the legacy selector. Companion
and golem priorities, the flag-gated composite switch, boss migration, and
multi-player parity tests are next. The pre-existing Scarab test flake is
recorded above and is not caused by this stage.
