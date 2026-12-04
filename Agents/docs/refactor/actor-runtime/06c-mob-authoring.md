# 06c - Mob authoring

Concrete plan for [06-encounter-contract.md](06-encounter-contract.md). Status: planned.

> **Read first:** [PLAN.md](PLAN.md), [SESSION.md](SESSION.md), [06-encounter-contract.md](06-encounter-contract.md),
> [06a](06a-contract-and-registry.md), [06b](06b-game-facade-split.md), and
> [RESEARCH.md](RESEARCH.md#mmo-server-and-mob-ai). This file is the decision guide; do not add a
> new mob framework before checking the layers below.

## Goal

Answer one question for every new mob: **where does its behavior live?** The default is data, then
a hook, then a code-only behavior, and only last an authored encounter. This keeps the long tail of
mobs out of `Game` and out of new C# classes.

## The four layers

### 1. Data and kit (default)

Use for most mobs:

- `MonsterVarieties` — base stats, aggro, attack range, movement;
- `GrantedEffects` — skills;
- `MonsterKit` — which skills, range, cooldown group, weight;
- `MonsterMods` — rarity/affix/aura/on-hit behavior;
- `MonsterStates`/`StateMachine` — visible states and transitions.

No code. The reactive planner (`MonsterAiPass`) chooses chase/cast/melee.

### 2. Hooks (small, module-owned)

Use when the behavior is a reaction, not a new actor loop:

```csharp
// Module load; dispose with the module lifetime.
module.Lifetime.Own(MonsterKitHooks.AddClipEventObserver((player, id, monster, parentEffect, eventName, now) =>
{
    if (eventName != "enrage" || monster.Variety?.Id != MyMob) return;
    // set a stat, play an effect, spawn one add
}));
```

Available hooks in `MonsterKitHooks`:

- `AddEffectFilter` — reject/allow an effect for a variety;
- `AddComboBindings` — extra `EmptyAction*` combos;
- `AddClipEventObserver` — react to a named clip event;
- `AddActionLifecycleObserver` — start/end of a skill action;
- `AddStateTransitions` — supply a custom `StateMachineData`.

Rules:

- hooks are module-owned (`module.Lifetime.Own`), no static mutable state;
- the hook may only read/mutate the monster it is given; a fight-wide change needs an encounter;
- if two modules need the same hook, keep the registration order deterministic.

### 3. Code-only mob behavior

Only when data + hooks cannot express it. Prefer the existing `IMonsterController` seam:

```csharp
sealed class MyMobController : IMonsterController
{
    public bool Matches(MonsterCatalog.Variety variety) => variety.Id == MyMob;
    public Task Bind(Player player, uint id, SpawnedMonster monster) { /* per-spawn setup */ return Task.CompletedTask; }
}
```

`MonsterControllers` is currently a **variety exclusion list** for the ordinary planner. `Name`,
`Matches`, `SkillsFor` and `Bind` have consumers; `Tick`, `OnDamaged`, `OnAddDied`,
`OnPlayerLeft` and `Cleanup` are dead today.

`IMonsterController` is internal to the Game assembly. Content/league modules use
`MonsterKitHooks`; if a content module ever needs a code-only mob, add a small public hook in Game
with a real consumer and a test, not a public controller interface by accident.

Do not add a second dispatcher. Delete or wire each dead hook with a real consumer; do not copy
TrinityCore's full virtual surface.

### Public hook decision

Default: **no public hook**. Use data (`MonsterKit`) or an existing `MonsterKitHooks` delegate.
Only when a real content/league mob cannot be expressed that way:

- the gap must be a concrete behavior, not "it would be convenient";
- add one narrowly scoped `MonsterKitHooks`-style delegate with a real consumer and a focused test;
- do not expose `IMonsterController` wholesale or add a second dispatcher;
- record the decision here and in the PR (`hook: <name>`, consumer, why data/hook was insufficient);
- if the hook is only for Game-owned content, keep it internal and skip the public surface.

A public interface is the last option, not the first; it becomes a mod binary contract and needs the
same care as a public `Game` method.

### 4. Authored encounter

Use when the mob needs:

- phases/intermissions, its own boss bar, per-viewer gates/doors;
- a timeline with multi-step casts and hazard order;
- a packet order that must be authored, not planned.

That is `IEncounter` + `Bind`/`Step` from [06a](06a-contract-and-registry.md). Examples: Abberath,
Garukhan, Maligaro, Ralakesh, the Act 10 bosses.

## Decision table

| Need | Layer | Example |
|---|---|---|
| "In range, cast skill X" | data/kit | Sand Spitter, most campaign mobs |
| "On clip event Y, buff/say/spawn one thing" | hook | a Voidshrieker-like reactive caster |
| "On death, explode/summon" | hook/observer | a deathrattle mob |
| "Own phase/bar/gates/timeline" | encounter | Abberath, Garukhan |
| "League-wide rule on many mobs" | module hook | Breach/Legion modifiers |
| "One unique mob with a new render/anim" | data + maybe controller | a quest unique |

## What we do not do

- No ECS/GOAP rewrite for mobs; the ordinary planner is already the reactive layer.
- No SmartAI clone or second event/action DSL. `MonsterKit` already covers skills/range/cooldowns;
  hooks cover reactions.
- No per-mob C# class by default; a new class is a maintenance cost.
- No fight state in a static hook; use an encounter if the state belongs to the area.

## Tests and evidence

- `MonsterControllerTests` — predicates stay disjoint and answer exactly as before.
- `BossKitsTests` — generated kits and effects unchanged.
- `CampaignActs6To10ParityTests` — catalog/drop parity.
- For a new hook: one focused test for its trigger and one live sample.
- For a new code-only mob: one focused test and one live sample; no sleeps.

## Commits

1. `docs(actor-runtime): define the mob authoring layers` — this file.
2. `chore(actor-runtime): audit the monster controller hooks` — list consumers and delete dead
   members (or move to Stage 7).
3. A real mob change goes in its own `feat(monsters): ...` commit, not in the contract stage.

## Acceptance

- A new mob can be added without touching `Game` and without a new static table.
- The decision table is followed; the PR names the chosen layer.
- `IMonsterController` has no member without a caller.
- `MonsterKit`/`MonsterKitHooks` remain the documented data/hook path.

## Read next

- [06b-game-facade-split.md](06b-game-facade-split.md) — why encounters, not mobs, get the context.
- [06d-migration-batches.md](06d-migration-batches.md) — how families move to `IEncounter`.
