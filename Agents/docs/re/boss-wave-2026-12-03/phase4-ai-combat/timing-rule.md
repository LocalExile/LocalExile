# Phase 4 — monster AI and combat: the timing rule (working notes)

Build: **3.29.3c release, build 327984**. Everything below was read in that build's client or in the server repository
at `F:\local exile` on 2026-12-03. The published finding is `Agents/docs/re/monster-ai-and-combat.md`; this file is the
long form with the raw readings and the dead ends.

---

## 0. The trap, and how the phase got around it

The brief warns that the client's monster AI is not in one address region: monsters share the generic action and effect
machinery with everything else (`DeployAction`, the effect spawners, the `ActionType` registrar, all in
`0x141260000`–`0x141980000`). A search by address finds the action system, not the monsters.

The way out, as the brief says, is to start from an action or a table row. This phase started from
`ActiveSkills`/`ActionTypes` rows whose `Id` starts with `monster` (44 distinct action types), and from
`MonsterVarieties` rows. Every address below was reached from such a row, never from a range.

## 1. The client's chain, link by link

### 1.1 Action → Animation.dat row

`scripts/re/action_animations.py` reads this out of the client's code: the action classes register by name at
`0x141947300` (name in `rcx`, factory in `rdx`), a factory allocates at `0x142c8cb50` and installs the vtable, and the
action's start (vtable `+0xf8`) asks for its animation one of four ways:

| routine | meaning |
|---|---|
| `0x141ba58f0` (`proj`) | the row in `edx` |
| `0x141b58830` (`attack`) | the row in `edx` |
| `0x141c9b060` (`melee`) | the row in `edx` |
| `0x141b720e0` (`dataOr`) | `GrantedEffects.Animation`, else the row in `edx` |
| `0x1419e9840` (`spell`) | a virtual: `+0x4d0`, or `+0x4e0` when `+0x210` returns 1 |

The upstream script opens `<REPO>/data/client.db`, which this checkout does not carry (the client tables live in the
server repository at `F:\local exile\data\client.db`). `action_animations_probe.py` in this directory is a thin
wrapper that imports the upstream module and re-implements only the database access.

Measured (the table is in the published finding, §1.2). Two shapes matter:

* the rows that are **literals** in the action's code — `MonsterMortarAroundCaster` asks for `SpellProjectile`
  (row 20), `MonsterAreaOfEffectSpell` for `SpellAreaOfEffect` (row 22), `MonsterSlam` for `GroundSlam` (row 13);
* the rows that are **run-time values** — every `proj` path on `MonsterMortarAttack`, `MonsterMortar`,
  `MonsterProjectileSpell`, `MonsterProjectileWeapon` and `MonsterSnipe` shows no literal row, because the row comes
  from the skill. The `dataOr` path's *first* choice is exactly that skill-supplied row, and its fallback is a literal
  (`Melee`, `Throw`, `SpectralThrow`, `Snipe`).

### 1.2 Row → ACT pool → clip

`Animation.dat`'s `Id` column is the pool key in the actor's `.act`: row 1 `Melee`, row 13 `GroundSlam`, row 20
`SpellProjectile`, row 22 `SpellAreaOfEffect`, row 26 `SpellProjectileLightning`, row 27 `SpellProjectileChaos`,
row 40 `Throw`, row 45 `Snipe`, row 58 `Frenzy`, row 82 `Puncture`, row 95 `SpectralThrow`.

The server's mirror agrees: the Sand Spitter's mortar skill (`GrantedEffects` 617 → `ActiveSkills` 537
`monster_mortar_attack` → `ActionTypes` 313 `MonsterMortarAttack`) resolves through `MonsterMortar` row 183, whose
`Animation` column is **20** = `SpellProjectile`; the Harvest Sandspitter's `GrantedEffects` 4511 carries
`Animation` = 20 directly.

**The clip inside the pool** — `0x141e9fa80`, read in the disassembler:

```
if ((((entry[10] & 4) == 0) || ((float)entry[8] <= requested)) &&
    (((entry[10] & 8) == 0 || (requested < (float)entry[9])))) {
    ...
    fVar16 = ((float)clip_length_ms / 1000.0) / requested;
    if (((((entry[10] & 1) == 0) || ((float)entry[6] <= fVar16)) &&
         (((entry[10] & 2) == 0 || (fVar16 < (float)entry[7])))) && (weight = entry[2]) != 0) {
        total += weight;
        uVar12 = (total == 0) ? FUN_140485490(&state) : FUN_140485560(&state, total);
        if (uVar12 < weight) current = candidate;      // the reservoir
    }
}
```

Three things in it:

1. the pool's entries are **filtered** by the requested duration (`& 4` / `& 8`) and by the clip-length ÷ duration
   ratio (`& 1` / `& 2`);
2. the draw is the client's bounded RNG (`0x140485560`, rejection sampling — the server's
   `AnimationVariantSelector.NativeRandom.Uniform` is the same algorithm);
3. the pick is replaced when the draw is below the entry's weight — the reservoir the server copies.

The server's `AnimationVariantSelector.Select` implements 2 and 3 and **not** 1.

### 1.3 Clip → contact keyframe

The rig's `.amd` gives, per animation, the length in ms and the events; the `contact` event carries its time and its
position in model space. The server's `client.db` holds this as `monster_contact_clips` (the legacy pool corpus) and
`monster_melee_clocks` (the variety's own `.ao` chain, with the clock metadata).

### 1.4 Keyframe → wall clock

`0x141b0d690` ("Copy timing state and select floating-point overrides by a path hash"):

```
request+0x28 = actor+0x1b0            // the actor's animation rate
request+0x2c = actor+0x1bc - actor+0x1b8   // the requested segment duration
request+0x30 = request+0x2c / request+0x28
...
// the actor's per-animation override table at actor+0x528, keyed by an animation path hash:
//   puVar6[4] overrides the budget, puVar6[5] overrides the slow-span cap
FUN_141b0d420(request, budget, spanCap);
```

`0x141b0d090` ("…Multiple slow_end events detected…") matches the clip's `slow_begin` / `slow_end` pair and returns the
two event vectors.

`0x141b0d420`:

```
actor = component lookup(request+0x38);
if (actor != 0 && (clamp = actor+0x554) != 0) {       // slow_animations_go_to_idle
    request+0x28 = actor+0x270;
    request+0x30 = request+0x2c / request+0x28;
}
(vectors[0], vectors[1]) = the clip's event vectors around the slow span;
if (vectors[0] == 0 || request+0x28 <= 0 || vectors[1]->+0xc <= vectors[0]->+0xc) {
    request+0x61 = 0;                                  // no slow span
} else {
    request+0x61 = 1;
    span = vectors[1]->+0xc - vectors[0]->+0xc;
    scaled = (budget / request+0x2c) * span;
    rest = (request+0x30 - budget) + scaled;
    if (scaled < rest) {
        if (spanCap == 0.0) spanCap = scaled * 8.0;   // the eight-times cap
        if (rest <= spanCap) spanCap = rest;
        request+0x58 = span / spanCap;                 // the span's rate
        request+0x5c = (request+0x2c - span) / (request+0x30 - spanCap);   // the rest's rate
        if (clamp) request+0x5c = 1.0;                  // natural speed, then idle
        FUN_141dc1460(controller+0x180, controller, request+0x5c);
    } else {
        request+0x61 = 0;
        FUN_141dc1460(controller+0x180, controller, request+0x28);
    }
}
```

So: the clip's events are dispatched by the timeline (`0x141dbbe70` → `0x141dbc010` → `0x141dbcd70`) under a rate
that is **not** in general "the clip stretched to the action's duration". Two special cases:

* the clip carries a **slow span**: the span is played at up to 8× its share, the rest at a rate that fills the
  remaining time;
* the actor's **`slow_animations_go_to_idle`** byte is set: the rest of the clip plays at rate 1.0 and the actor idles
  afterwards — the clip is **not** stretched.

The server's `AnimationEventClock` has the same shape (the eight-times cap, the rate-1.0 tail, "the rest of the clip is
not stretched"). What it does not have is the client's budget: the client's budget is the actor's per-animation
override, the server's is the clip's length (`budgetSeconds ?? length`). That difference is the open point in the
published finding, §4.

### 1.5 The event itself

* `0x141b9f8f0` ("Dispatches the observer") matches `event+0x38:u16 == 0x9b8d` and, through `0x141b9fcc0`, converts the
  event's model-space position to world space — the contact point.
* `0x1413c2b90` is the melee action's own contact (`MeleeAttackActionClientImpl::ContactAttack`).
* `0x141944380` looks the event id up in the controller's current track and schedules the action at its time − 0.01 s.

**Dead end, kept for the next reader:** the event id `0x9b8d` has no name. The client's event-name hash is
`0x1400f3f00` — FNV-1a 32 over the bytes with basis **0** and prime `0x01000193`, folded to 16 bits by
`(h >> 16) ^ (h & 0xFFFF)` — and under it `contact` hashes to **`0x1b8d`**, `trigger_proj` to `0xdd14`, `slam` to
`0x6652`, `hit_ground` to `0x72b2`. Brute force over the 1,189 event names in `monster_contact_clip_events` and over
every quoted string in the 1,548 `.amd` files cached in the RE project found **no** name hashing to `0x9b8d` (the only
hit anywhere is the animation *name* `grp_l_wing_top_07`). Variants tried: basis 0 / `0x811C9DC5` / `0x01000193` /
5381 / `0xFFFFFFFF` / `0x9E3779B9`; multiply-then-xor and xor-then-multiply; four folds; UTF-8, UTF-16LE and UTF-16BE;
the prefixes `on_animation_event_`, `on_event_`, `animation_event_`, `event_`, `on_custom_event_`,
`projectile_on_event_`, `anim_event_`, `on_animation_` and the suffixes `_event`, `_anim`, `_animation`. So `0x9b8d`
is either an id the `.amd` loader assigns by another route or an id of a different kind; the `.amd` loader is not
reachable from the binary's strings (`once`, `loop` and any file name are absent from the client's string table).

## 2. The server's side, read

| server file | what it decides |
|---|---|
| `src/GameServer.Gateway/Combat/AnimationEventClock.cs` | the client's playback model |
| `src/GameServer.Gateway/Skill/AnimationVariantSelector.cs` | the client's reservoir and RNG |
| `src/GameServer.Gateway/Skill/SkillCatalog.cs` | `MonsterClipContact`, `MonsterContact`, `MeleeClock`, `CastMs`, `LaunchFrames` |
| `src/GameServer.Gateway/Monster/MonsterCatalog.cs` | `AttackMs` (= `MonsterVarieties.AttackSpeed`), `SlowAnimationsGoToIdle` (= the `.ot`'s `actor_slow_animations_go_to_idle`) |
| `Modules/Core/Game/Monster/Monsters.cs` | `MonsterReleaseFor` (169), `MonsterMeleeContactSeconds` (2288), `BeginMonsterMeleeClockLocked` (2295), `MonsterLaunchDelay` (1910), the contact paths (2519-2667) |
| `Modules/Core/Game/Monster/MonsterContactSystem.cs` | the frame-driven melee contact queue |
| `Modules/Core/Game/Monster/MonsterActions.cs` | a development command; it plays an actor skill and owes no hit |
| `Modules/Core/Game/Skill/AttackTiming.cs`, `SpellCastTiming.cs`, `AttackSkillHit.cs`, `SkillHitPlan.cs` | the **player's** timing and hit routing; monsters do not use them |

The action's duration (`Monsters.cs:645-646`):

```
double swing = !kingActor && effect >= 0 && catalog.IsSpell(effect) && catalog.CastTimeMs(effect) > 0
    ? catalog.CastTimeMs(effect) / 1000.0 : variety.AttackMs / 1000.0;
```

## 3. The numbers

`probe_monster_clocks.py` (this directory) re-measures everything below from `F:\local exile\data\client.db`.

### Sand Spitter — `Metadata/Monsters/LeagueBlight/Generic/SandSpitter`

* `AttackSpeed` 1005 ms; `Melee` and `SpellProjectile` pools: `attack1` (1000 ms, contact 375), `attack2` (1000 ms,
  contact 299); the type's `actor_slow_animations_go_to_idle` is null (its type row is the shared
  `Metadata/Monsters/BreachBosses/MonsterSpawners/BreachFire`).
* projectile skill `MMASandSpitterProjectile` (617), cast time 1000 ms.

| | server | client |
|---|---|---|
| melee hit | 0.377 s / 0.300 s | same |
| shot leaves | 0.375 s / 0.299 s | same |

### Harvest Sandspitter — `Metadata/Monsters/LeagueHarvest/Blue/HarvestSandspitterT1`

* `AttackSpeed` 1500 ms; the variety's type row (`MonsterTypesKey` 2851) is
  `Metadata/Monsters/CrimsonPriest/CrimsonPriestCloneStandalone`, whose `actor_slow_animations_go_to_idle` = **1**.
* `Melee`: `attack1` (1000, contact 416, slow 273→303), `attack2` (1000, contact 416, slow 268→303).
* `SpellProjectile`: `attack1_01` (1000, contact 359, slow 273→303), `attack2_01` (1000, contact 313, slow 268→303).
* projectile skill `MMAHarvestSandspitterMortar` (4511), cast time 1000 ms.

| | server | client | gap |
|---|---|---|---|
| melee hit `attack1` | 0.626 s | 0.626 s | — |
| melee hit `attack1`, linear | 0.624 s | 0.626 s | 2 ms early |
| melee hit `attack2` | 0.661 s | 0.661 s | — |
| melee hit `attack2`, linear | 0.624 s | 0.661 s | 37 ms early |
| shot leaves `attack1_01` | 0.359 s | 0.359 s | — |
| shot leaves `attack2_01` | 0.313 s | 0.313 s | — |

**The lesson of this pair:** the release agrees because the spell's cast time (1000 ms) equals its release clip's
length (1000 ms); the melee hit differs because the swing (1500 ms) outlasts its clip (1000 ms). The server's melee
clock models the client's rate; the release path does not.

### Corpus counts

| | |
|---|---|
| varieties in `monster_contacts` | 10,689 |
| with a `SpellProjectile` pool | 1,141 |
| with a `Melee` pool | 2,210 |
| clips in the projectile pools (`SpectralThrow`, `Throw`, `SpellProjectile*`, `BarrageFireMain`, `ChannelBow`) | 5,788 |
| projectile-pool clips with a `slow_begin` event | 148 |
| non-`Melee` clips with a `slow_begin` event | 2,375 |
| `Melee` clips with a `slow_begin` event | 311 |
| `monster_melee_clocks` rows | 15,400 (14,910 with the clock flag; 839 with a slow span) |
| `monster_contact_clips` rows | 46,246 (110 with a budget; **no** slow-span columns) |
| (monster spell, release clip) pairs | 20,552 — the cast time is longer than the clip in 5,873, shorter in 11,327, equal in 3,352 |
| pairs whose clip carries a slow span | 209 |
| measured launch-frame rows | 17 monster skills |
| object types with `actor_slow_animations_go_to_idle` | 3,775 true / 2,066 false / 4,842 unknown |

### The two clip corpora

For every variety that has both, the `monster_melee_clocks` pool and the legacy `monster_contact_clips` `Melee` pool
are the same clips in the same order: **9,803** varieties compared, **0** differences. (A first comparison that joined
on the profile instead of the variety produced 1,422 false differences — the clock table is per variety, the legacy
table per profile.)

## 4. The divergences, in one place

* **D1** the release path is linear (`contact/length × duration`); the client's release goes through the track's rate,
  which is not linear with a slow span, nor under the clamp. The melee path models this; the release path does not.
  The two agree whenever the action fits its clip (the common 1000 ms / 1000 ms case) and part company when it does
  not: the cast time is longer than the release clip in 5,873 of the 20,552 (spell, clip) pairs.
* **D2** the release path's table has no slow-span columns, although 148 of the 5,788 projectile-pool clips carry a
  `slow_begin` (2,375 of the non-`Melee` clips do). Fix: extract the span for the release pools, not the formula.
* **D3** the clip choice ignores the client's eligibility filters (`0x141e9fa80`): the server can pick a clip the
  client would not play.
* **D4** the melee clock covers only the native `Melee` action; every spell/bow/thrown monster action is linear.
* **D5** the fallbacks are guesses (the melee pool's fraction, else 0.5) and they are the common case: 1,141 of 10,689
  varieties have a projectile pool, and 17 monster skills have a measured launch frame.
* **agrees**: the action → row → pool chain; the action's duration; the melee clock model; the reservoir; the two clip
  corpora.

## 4a. Build identity

Every address was read in `Client/Game.patched.exe`; the release `Client/Game.exe`
(sha256 `cc8aa38345be2a837575215d2ce142ebecf7b007345843265b335ebb8ac5964c` — the 3.29.3c build the database knows)
carries byte-identical code at each of them, so the addresses are the release's.

## 5. What stayed not-established

See the published finding, §4: the name of the event `0x9b8d`; the client's budget versus the server's; the
eligibility filters' data.

**Part B was closed late.** Phase 1's `Agents/docs/re/monster-skills.md` was written at 09:26, after this phase
started, so the action-choice half was done in a second pass (the published finding, §5): phase 1 owns *which* effect
the server offers and in what order (the client has no kit-ordering rule at all — that is the server's own), and
phase 4 owns *how long* that action takes and when its contact falls. The join is one line: effect → action class →
the Animation.dat row that action asks for → the ACT pool → the clip → the clip's `contact` event.

## 5a. Part B — the join with phase 1

| step | the Sand Spitter | where |
|---|---|---|
| the effect the server's kit keeps | `MMASandSpitterProjectile` (617) | phase 1 |
| its `ActiveSkills` row | 537, `monster_mortar_attack` | phase 1 |
| the action class the client registers | `MonsterMortarAttack` | phase 4 |
| the Animation.dat row that action asks for | the skill's own row; the pool `SpellProjectile` (20) | phase 4 |
| the clip | `attack1` (1000 ms, contact 375) or `attack2` (1000, contact 299) | phase 4 |
| the action's duration | the skill's cast time, 1000 ms | phase 4 |
| **the shot leaves** | **0.375 s** (or 0.299 s) | phase 4 |

Phase 1 measured **4,074** varieties losing an effect the client can play; those monsters lose the contact too, so
their timing is the server's invention as well.

The client's one ordering-ish rule (inferred-from-caller): `0x141944380` schedules an action at another animation's
contact event's time − 0.01 s. Whether any monster uses that chain is **not-established** here: no monster's
`.ao`/`.act` in the corpus names another action in an event.

## 6. Contradictions and next steps

* The client's budget (the actor's per-animation override at `actor+0x528`, keyed by an animation path hash) and the
  server's budget (the clip's length) are **not provably the same quantity**. If they differ, `AnimationEventClock` is
  right in shape and wrong in numbers for the clips that carry an override. Next step: read the actor's override table
  out of the client's data (or out of a live session) and compare it with the clip lengths.
* `0x141b0d420`'s index name is **wrong**: it is called "Looks the component up by interned key", which is the
  *callee* `0x14013dbf0`'s job. The function itself sets the animation track's playback rate. Same for `0x141b0d090`,
  whose name names only its error string. Both are disputes, not new names — see `names.jsonl`.
* The release path's own formula is defensible when the action's duration equals the clip's length (the common
  1000 ms / 1000 ms case), which is why most monsters look right. The divergence bites when the two differ: a long
  cast, a short clip, or a clip with a slow span.
* `MonsterLaunchDelay`'s measured launch frames (17 skills) are the only *measured* release times in the server; they
  are frames of 33 ms counted from the action's 0x1ab. If a skill has one, the server ignores the clip contact
  entirely. Next step: check whether those 17 rows agree with the clip contacts computed here — a disagreement would
  say which of the two the client honours.
