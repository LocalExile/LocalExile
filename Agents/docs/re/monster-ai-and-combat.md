# Monster AI and combat: the action, the contact and the cast timing

Phase 4 of the boss wave (2026-12-03). Build: **3.29.3c release, build 327984** (the addresses below are that build's
code addresses; they hold for every allowed build).

Evidence classes used here: `read-in-disassembler` (read the bytes at that VA in the 3.29.3c client),
`read-in-build` (read it in the server or in the client's own tables), `inferred-from-caller` (only the call site was
read), `not-established` (could not be established; the reason is given).

This document answers the question the server's timing classes are guessing at: **when does a monster's attack land and
when does its projectile leave, according to the client's own code, and does the server agree?**

---

## 1. The rule, in five steps

A monster's action does not "hit after N seconds". The client plays a **clip**, and the hit or the shot happens at a
**named animation event** of that clip. The chain is:

1. **The action names an Animation.dat row.** The action classes register by name at `0x141947300`; a factory allocates at
   `0x142c8cb50` and installs the vtable; the action's start (vtable `+0xf8`) asks for its animation one of four ways:
   `proj` `0x141ba58f0` (the row in `edx`), `attack` `0x141b58830`, `melee` `0x141c9b060`, `dataOr` `0x141b720e0`
   (`GrantedEffects.Animation`, else the row in `edx`); a spell action's row is a virtual (`+0x4d0`, or `+0x4e0` when
   `+0x210` returns 1). *(read-in-disassembler; measured with `scripts/re/action_animations.py` — the probe is
   `boss-wave-2026-12-03/phase4-ai-combat/action_animations_probe.py`.)*
2. **The row's Id is the ACT pool key.** `Animation.dat` row 1 is `Melee`, row 20 is `SpellProjectile`, row 22 is
   `SpellAreaOfEffect`, row 13 is `GroundSlam`, row 58 is `Frenzy`, row 82 is `Puncture`. The actor's `.act` file has a
   pool under that name. *(read-in-build: the client's `Animation` table and the monster `.act` files.)*
3. **The clip inside the pool** is chosen by the client at `0x141e9fa80`: the pool's entries are first **filtered** —
   the requested duration against the entry's declared minimum and maximum (`entry flags & 4` / `& 8`), and the clip's
   natural length ÷ the requested duration against the entry's declared minimum and maximum ratio (`& 1` / `& 2`) —
   and the survivors are drawn with the client's **weighted reservoir**: the weights accumulate, the draw is a bounded
   random (`0x140485560`, rejection sampling) over the accumulated total, and the current pick is replaced when the
   draw is below that entry's weight. *(read-in-disassembler.)*
4. **The contact keyframe** is the clip's `contact` event in the rig's `.amd` (the server's `monster_contact_clips` and
   `monster_melee_clocks`), with its position in model space. *(read-in-build.)*
5. **The wall-clock time of that keyframe** is decided by the playback rates the client computes for the track:
   `0x141b0d690` copies the actor's timing state into the request and looks up a per-animation override; `0x141b0d090`
   matches the clip's `slow_begin` / `slow_end` events; `0x141b0d420` then sets the track's rate — one rate for the
   whole clip, or **two** rates when the clip has a slow span: the span may be played at up to **eight times** its
   share, the rest of the clip at a rate that fills the remaining time, or at rate **1.0** (natural speed) when the
   actor's `slow_animations_go_to_idle` byte is set, in which case the actor idles after the clip. *(read-in-disassembler.)*

> **The rule in one sentence:** the hit lands and the shot leaves at the clip's `contact` event, at the wall-clock time
> that event reaches under the track's playback rate — which is *not* in general
> `action duration × contact / clip length`.

3.29.3b: the client dispatches that event through the animation timeline to the actor's listener: the
controller's track update `0x141dbbe70` → `0x141dbc010` → the dispatcher `0x141dbcd70` *(the pinned
3.29.3b research's chain, `Agents/docs/re/projectiles/animation-and-release.md` §3 — code addresses hold
for every allowed build)*.

The **release point** is read by the contact observer at `0x141b9f8f0`, which matches the event id
`0x9b8d` and hands the event to the local-to-world position adapter `0x141b9fcc0`; the **melee action**
has its own contact path
(`MeleeAttackActionClientImpl::ContactAttack`, `0x1413c2b90`); and an action can be *scheduled* on a contact event
(`0x141944380` looks the event id up in the controller's current track and takes its time − 0.01 s).

### 1.1 The action's duration

The server already has this right, and it is worth stating because the two cases differ:

| the action | its duration | source |
|---|---|---|
| a monster's melee swing | `MonsterVarieties.AttackSpeed` ms | `Monsters.cs:646`, `MonsterCatalog.cs:36` |
| a monster's spell | the skill's cast time (`GrantedEffects.CastTime`) ms | `Monsters.cs:645`, `SkillCatalog.cs:1802` |

*(read-in-build.)* The **clip** is then fitted to that duration; the contact's offset inside the duration follows from
step 5, not from a fixed fraction.

### 1.2 Which row each monster action asks for

Measured with `scripts/re/action_animations.py` over the 3.29.3c client. `runtime` means the row is not a literal in the
action's code: it comes from the skill at run time (the `dataOr` path's first choice is `GrantedEffects.Animation`).

| action | vtable | row asked for | how |
|---|---|---|---|
| `Melee` | `0x1435219a8` | `Melee` (row 1) | melee `0x141c9b060` |
| `Frenzy` | `0x14355a9d8` | `Frenzy` (row 58) | melee |
| `Puncture` | `0x14353d088` | `Puncture` (row 82) | melee |
| `MonsterMortarAttack` | `0x143362fa0` | `Melee` (row 1) / runtime | dataOr / proj |
| `MonsterMortar` | `0x1433512f8` | runtime | proj |
| `MonsterMortarAroundCaster` | `0x143351a88` | `SpellProjectile` (row 20) | proj |
| `MonsterProjectileSpell` | `0x1434d5608` | runtime | proj |
| `MonsterProjectileWeapon` | `0x143526a90` | `SpectralThrow` (95) / `Throw` (40) / runtime | dataOr / proj |
| `MonsterProjectileEquippedWeapon` | `0x14336b388` | `Throw` (row 40) / runtime | dataOr / proj |
| `MonsterFadingProjectileSpell` | `0x14334ce60` | `SpellProjectile` (row 20) | proj |
| `MonsterSoulrend` | `0x14334a808` | `SpellProjectileChaos` (row 27) | proj |
| `MonsterFrostFury` | `0x14334e570` | `SpellProjectileLightning` (row 26) | proj |
| `MonsterStormBurst` | `0x1433538f0` | `SpellProjectileLightning` (row 26) | proj |
| `MonsterAreaOfEffectSpell` | `0x143546cf8` | `SpellAreaOfEffect` (row 22) | spell (virtual) |
| `MonsterTornado` | `0x1433d2680` | `SpellAreaOfEffect` (row 22) | spell (virtual) |
| `MonsterDetonateDeadArea` | `0x1432d4440` | `SpellAreaOfEffect` (row 22) | spell (virtual) |
| `MonsterSlam` | `0x14332e590` | `GroundSlam` (row 13) | attack `0x141b58830` |
| `MonsterSelfSlam` | `0x143331f80` | `GroundSlam` (row 13) | attack |
| `MonsterSnipe` | `0x143527a08` | `Snipe` (row 45) / runtime | dataOr / proj |
| `MonsterIceSpearAttack` | `0x143525af0` | `Melee` (row 1) / runtime | dataOr / proj |

*(read-in-disassembler.)* The row agrees with the server's mirror: the Sand Spitter's mortar skill resolves to
`MonsterMortar` row 183, whose `Animation` column is **20** = `SpellProjectile`, and the Harvest Sandspitter's
`GrantedEffects` row 4511 carries `Animation` = 20 directly. *(read-in-build.)*

---

## 2. The offsets, measured

Two monsters from the client's own tables (`data/client.db`: `monster_contacts`, `monster_contact_clips`,
`monster_melee_clocks`, `monster_contact_clip_events`, `MonsterVarieties`, `GrantedEffects`).

### 2.1 Sand Spitter — `Metadata/Monsters/LeagueBlight/Generic/SandSpitter`

* melee action duration `AttackSpeed` = **1005 ms**; rig `Art/Models/MONSTERS/sandspitter/rig.amd`.
* `Melee` pool: `attack1` (length 1000 ms, contact 375 ms), `attack2` (length 1000 ms, contact 299 ms).
* `SpellProjectile` pool: the same two clips.
* the actor's `slow_animations_go_to_idle` is **not resolved** for this variety (its type row is the shared
  `Metadata/Monsters/BreachBosses/MonsterSpawners/BreachFire`, flag null), so no clamp applies.
* the projectile skill is `MMASandSpitterProjectile` (`GrantedEffects` 617), cast time **1000 ms**.

| what | the server computes | the client's rule |
|---|---|---|
| melee hit | 375/1000 × 1.005 = **0.377 s** (`attack1`), 0.300 s (`attack2`) | same (no span, no clamp) |
| shot leaves | 375/1000 × 1.000 = **0.375 s** (`attack1`), 0.299 s (`attack2`) | same |

### 2.2 Harvest Sandspitter — `Metadata/Monsters/LeagueHarvest/Blue/HarvestSandspitterT1` (the slow-span case)

* melee action duration `AttackSpeed` = **1500 ms**; the actor's `slow_animations_go_to_idle` = **1** (true; the variety's
  type row is `Metadata/Monsters/CrimsonPriest/CrimsonPriestCloneStandalone`).
* `Melee` pool: `attack1` (length 1000 ms, contact **416 ms**, slow span **273 → 303 ms**), `attack2` (length 1000 ms,
  contact 416 ms, slow span 268 → 303 ms).
* `SpellProjectile` pool: `attack1_01` (length 1000 ms, contact **359 ms**, slow span 273 → 303 ms), `attack2_01`
  (length 1000 ms, contact **313 ms**, slow span 268 → 303 ms).
* the projectile skill is `MMAHarvestSandspitterMortar` (`GrantedEffects` 4511), cast time **1000 ms**.

| what | the server computes | the client's rule | difference |
|---|---|---|---|
| melee hit (`attack1`) | **0.626 s** (`AnimationEventClock`) | 0.626 s | — |
| melee hit, if linear | 0.624 s | 0.626 s | the linear model is **2 ms early** |
| melee hit (`attack2`) | **0.661 s** | 0.661 s | — |
| melee hit, if linear | 0.624 s | 0.661 s | the linear model is **37 ms early** |
| shot leaves (`attack1_01`) | **0.359 s** (linear) | 0.359 s | — (the cast time equals the clip length, so no stretch) |
| shot leaves (`attack2_01`) | **0.313 s** (linear) | 0.313 s | — |

The melee hit of this monster is the case where the server's clock model earns its keep: the clip's contact sits 113 ms
**after** the slow span, and the span is what absorbs the extra time the 1500 ms action asks of a 1000 ms clip. The shot
of the same monster agrees, because its cast time (1000 ms) equals its release clip's length (1000 ms) — **the release
path is right whenever the action fits the clip, and wrong whenever it does not.**

---

## 3. The server's mirror, and every divergence

The server's timing classes:

| server file | what it decides |
|---|---|
| `src/GameServer.Gateway/Combat/AnimationEventClock.cs` | the client's playback model: a clip event's time under the action's duration, the slow span and the budget |
| `src/GameServer.Gateway/Skill/AnimationVariantSelector.cs` | the client's clip choice: the native RNG and the ACT-order weighted reservoir |
| `Modules/Core/Game/Monster/Monsters.cs` (`MonsterReleaseFor`, `MonsterMeleeContactSeconds`, `BeginMonsterMeleeClockLocked`, `MonsterLaunchDelay`) | which clip a monster's action plays and when its contact is |
| `Modules/Core/Game/Skill/AttackTiming.cs`, `SpellCastTiming.cs`, `AttackSkillHit.cs`, `SkillHitPlan.cs` | the **player's** attack/cast timing and hit routing — none of it is used for monsters |
| `Modules/Core/Game/Monster/MonsterActions.cs` | a development command that plays one of the monster's own actor skills; it owes no hit |

### D1 — the release path is linear; the client's is not *(read-in-disassembler vs read-in-build)*

`MonsterReleaseFor` (`Monsters.cs:169`) returns `clip.ContactFraction` = `contact ms / clip length`, and
`Monsters.cs:2639` turns that into `startedAt + seconds × fraction`; `MonsterLaunchDelay` (`Monsters.cs:1910`) does the
same when the skill has no measured launch frame. The client's release is the clip's `contact` event dispatched through
the track's rate (`0x141b0d420`), and the two agree **only** when the clip has no slow span and the actor's
`slow_animations_go_to_idle` byte does not change the rate.

The melee path models the client's rate correctly (`AnimationEventClock`); the release path does not. Three cases where
the two part company:

| case | the client | the server's release |
|---|---|---|
| the clip carries a `slow_begin`/`slow_end` span and the action does not fit the clip's budget | the span is played slowed down (up to 8× its share) and the rest of the clip at another rate | a linear `contact/length × duration` |
| the actor's `slow_animations_go_to_idle` is set and the action outlasts the clip | the clip is not stretched: it plays at the actor's own rate and the actor idles afterwards, so the contact lands at its natural time | a linear `contact/length × duration`, which is **later** |
| the clip's budget is not its own length | the client's budget is the actor's per-animation override (`actor+0x528`) | the server substitutes the clip's length (`budgetSeconds ?? length`); the `budget` column is non-null for only **110** of 46,246 clips |

How often: of the **20,552** (monster spell, release clip) pairs in the corpus, the spell's cast time is **longer**
than its release clip in **5,873** (29 %), **shorter** in 11,327 (55 %) and equal in 3,352 (16 %); **209** of the pairs
use a clip that carries a slow span.

### D2 — the release path's data cannot express the slow span *(read-in-build)*

`monster_contact_clips` (the table the release path reads) has columns `profile, pool, ord, animation, budget, contact,
index, length, position, weight` — **no `slow_begin` / `slow_end`**. Only `monster_melee_clocks` carries them. Yet
**2,375** non-`Melee` clips in the corpus have a `slow_begin` event, **148** of them in the projectile pools
(`SpectralThrow`, `Throw`, `SpellProjectile*`, `BarrageFireMain`, `ChannelBow`; 5,788 clips in those pools). The
release path therefore cannot model the span even in principle: the fix is to extract `slow_begin` / `slow_end` for the
release pools too, not to change the formula.

### D3 — the clip choice ignores the client's eligibility rules *(read-in-disassembler)*

`AnimationVariantSelector.Select` reproduces the client's reservoir faithfully — accumulate the weights, draw a bounded
random over the total, replace the pick when the draw is below the entry's weight. But the client **filters the pool
first** (`0x141e9fa80`): an entry is eligible only if the requested duration is inside its declared minimum and maximum,
and only if the clip's natural length ÷ the requested duration is inside its declared ratio bounds. The server draws
from the whole pool, so it can pick a clip the client would never play — and then time the hit by that clip's contact.

### D4 — the melee clock covers only the native `Melee` action *(read-in-build)*

`BeginMonsterMeleeClockLocked` (`Monsters.cs:2295`) requires `catalog.ActionName(attack.SkillId) == "Melee"`. Every
spell, bow and thrown monster action therefore falls back to the linear model (`Monsters.cs:2652`) or to the measured
launch frame. The clock model is available and would apply to the melee clips of those actions too.

### D5 — the fallbacks are guesses, and they are the common case *(read-in-build)*

When a variety has no pool for the skill's animation key, the release falls back to the **melee** pool's contact
fraction, and with neither, to **0.5** — half the action duration (`Monsters.cs:2652`, `Player.cs:193`). Only
**1,141** of the **10,689** varieties carry a `SpellProjectile` pool, and **2,210** carry a `Melee` pool. The measured
launch-frame table (`SkillCatalog.MonsterLaunchFrameRows`) covers **17** monster skills; everything else uses the linear
fraction. So for most ranged monsters the shot's departure time is a guess, and the guess is at its largest exactly when
the action is much longer than the clip.

The actor's `slow_animations_go_to_idle` — the flag that decides whether a long action stretches its clip or plays it at
natural speed and idles — is set for **3,775** of the 10,683 object types, explicitly off for 2,066 and **unknown for
4,842**. A variety whose type is unresolved (like the Blight Sandspitter, whose type row is the shared
`Metadata/Monsters/BreachBosses/MonsterSpawners/BreachFire`) is timed as if the flag were off.

### D6 — what agrees *(read-in-build)*

* the action → row → pool → clip chain is right: the server's pool key comes from the same `Animation.dat` row the
  client asks for (`MonsterMortar.Animation` = 20 = `SpellProjectile` for the Sand Spitter);
* the action's duration is right: the variety's `AttackSpeed` for a swing, the skill's cast time for a spell;
* the melee clock model is the right shape, and the slow-span case is handled;
* the reservoir is a faithful copy of the client's;
* the two clip corpora agree with each other: for every variety that has both, the `monster_melee_clocks` pool and the
  legacy `monster_contact_clips` `Melee` pool are the same clips in the same order (**9,803** varieties checked, **0**
  differences).

---

## 4. What stayed not-established

* **The name of the animation event whose id is `0x9b8d`.** The client's own event-name hash is
  `0x1400f3f00` (FNV-1a 32 over the bytes, basis 0, prime `0x01000193`, folded to 16 bits by
  `(h >> 16) ^ (h & 0xFFFF)`) — *(read-in-disassembler)*. Under that hash the `.amd` event named `contact` is
  **`0x1b8d`**, not `0x9b8d`. Neither the 1,189 event names the server's tables hold, nor the names in the 1,548 `.amd`
  files cached in the RE project, hashes to `0x9b8d` (the only hit anywhere is an animation *name*,
  `grp_l_wing_top_07`). So `0x9b8d` is either an id the `.amd` loader assigns by another route, or an id of a different
  kind than a name hash. **What is established** is that the client's release and contact-point observer matches
  `0x9b8d`, that the melee action has its own contact path, and that the server's `.amd` event named `contact` carries
  the keyframe the server times by. **What is not established**: that those are the same event.
  *(missing: the `.amd` loader's event-id assignment, which is not reachable from the strings in the binary — the
  `.amd` is read through the asset pipeline, and neither `once`/`loop` nor a file name appears in the client's string
  table.)*
* **The exact mapping of the client's rate parameters onto `AnimationEventClock`.** The client's budget comes from the
  **actor's** per-animation override table (`actor+0x528`, keyed by an animation path hash, read at `0x141b0d690`),
  where the server substitutes the clip's own length (`budgetSeconds ?? length`). The shape agrees — the eight-times cap,
  the rate-1.0 tail under `slow_animations_go_to_idle`, the "the rest of the clip is not stretched" rule — but the two
  budgets are not provably the same quantity from the code read so far. *(missing: the actor's override table's
  contents.)*
* **The client's eligibility filters' data.** The rules are read (`0x141e9fa80`), but the entries' declared minimum and
  maximum durations and ratios are not in the server's extracted tables, so the filter cannot be reproduced yet.
* **The ordinary monster's action choice** (which of a monster's granted effects runs when, and in what order) — see §5.

---

## 5. Part B: the kit-driven action choice — **done, joined to phase 1**

Phase 1's finding is in `Agents/docs/re/monster-skills.md` (written 2026-12-03 09:26, after this phase started). Its
rule, in its own words:

> A monster's granted effect becomes an attack **iff its `ActiveSkills` row names an ActionType the client
> registered**. The client then plays the action class registered under that name, whose registry key is the
> `ActionTypes` row's `HASH16` = `fold(FNV-1a(Id))`. The *server* decides which granted effects are offered; the
> client's vocabulary decides what can be played at all.

**Which effect runs when, and in what order, is therefore the server's own choice** — phase 1 measured that the
client has no kit-ordering or cooldown rule to check against (`BossKits.Choose`, `KitSkillConstraints`,
`CooldownGroup` are the server's). What the client contributes is the **shape** of each action in that order, and this
phase is the half that measures it. The two halves join in one line:

> effect (phase 1) → the action class it plays → the **Animation.dat row** that action asks for → the **ACT pool** →
> the **clip** → the clip's **`contact` event** → when the hit lands or the shot leaves (phase 4); and the action's
> **duration** (the variety's `AttackSpeed` for a swing, the skill's cast time for a spell) is what the clip is
> fitted to.

**The join, worked through.** The Sand Spitter:

| step | value | where |
|---|---|---|
| the effect the server's kit keeps | `MMASandSpitterProjectile` (`GrantedEffects` 617) | phase 1 |
| its `ActiveSkills` row | 537, `monster_mortar_attack` | phase 1 |
| the action class the client registers under that name | `MonsterMortarAttack` | phase 4 (the registry) |
| the Animation.dat row that action asks for | the skill's own row; the pool `SpellProjectile` (row 20) | phase 4 |
| the clip the client picks from that pool | `attack1` (1000 ms, contact 375) or `attack2` (1000 ms, contact 299), chosen by the sequence-seeded reservoir | phase 4 |
| the action's duration | the skill's cast time, 1000 ms | phase 4 |
| **the shot leaves** | **0.375 s** (or 0.299 s) after the action starts | phase 4 |

**What phase 4 adds to phase 1's divergences.** Phase 1 measured that **4,074** varieties lose at least one effect the
client can play, and that **145** of them carry a boss life bar. Those are not only *missing abilities*: an effect that
is never played has no contact either, so the server's timing for those monsters is its own invention as well. And the
other way round: an effect the server *does* play is timed by the clip the client plays — which is why the divergences
in §3 matter only for the effects the kit actually keeps.

**The client's one ordering-ish rule** *(inferred-from-caller)*: `0x141944380` looks a contact event id up in the
controller's current track and schedules an action at that event's time − 0.01 s, so a client action can be chained to
*another* animation's contact. Whether any monster's kit uses that chain is **not-established** here: no monster's
`.ao`/`.act` in the corpus carries an event that names another action.

**Order of the server's own kit** *(read-in-build)*: `BossKits.Choose` with the cooldown groups; the action's duration
(`MonsterAttack.Seconds`) is what the AI's busy period (`m.BusyUntil`) is set from, so a longer cast pushes the next
action out. That is the server's rule and the client has nothing to say about it.

---

## 6. Coverage

**Build identity.** Every address below was read in `Client/Game.patched.exe`; the release `Client/Game.exe`
(sha256 `cc8aa38345be2a837575215d2ce142ebecf7b007345843265b335ebb8ac5964c`, the 3.29.3c build the database knows) carries
**byte-identical code** at each of them, so the addresses are the release's. *(read-in-build.)*

**Read in the client (3.29.3c):** `0x141e9fa80` (clip eligibility and reservoir), `0x141b0d690` (timing state and the
per-animation override), `0x141b0d420` (the playback rates), `0x141b0d090` (the slow-span match), `0x1400f3f00` (the
event-name hash), `0x141b9f8f0` and `0x141b9fcc0` (the contact observer), `0x1413c2b90` (the melee contact), `0x141944380`
(the action scheduled on a contact event), and the action classes of §1.2 through `scripts/re/action_animations.py`.

**Read in the server:** `MonsterActions.cs`, `MonsterContactSystem.cs`, `Monsters.cs` (the contact, release and clock
paths), `MonsterCatalog.cs`, `SkillCatalog.cs`, `AnimationEventClock.cs`, `AnimationVariantSelector.cs`,
`AttackTiming.cs`, `SpellCastTiming.cs`, `AttackSkillHit.cs`, `SkillHitPlan.cs`, `BossKits.cs`, `DepravedTrinity.cs`.

**The corpus, measured:**

| | |
|---|---|
| varieties in `monster_contacts` | 10,689 |
| with a `SpellProjectile` pool | 1,141 |
| with a `Melee` pool | 2,210 |
| clips in the projectile pools | 5,788 |
| projectile-pool clips with a slow span | 148 |
| non-`Melee` clips with a slow span | 2,375 |
| `monster_melee_clocks` rows | 15,400 (14,910 with the clock flag; 839 with a slow span) |
| `monster_contact_clips` rows | 46,246 (110 with a budget; **no** slow-span columns) |
| (monster spell, release clip) pairs | 20,552 — the cast time is longer than the clip in 5,873, shorter in 11,327, equal in 3,352 |
| measured launch-frame rows | 17 monster skills |
| object types with `actor_slow_animations_go_to_idle` | 3,775 true / 2,066 false / 4,842 unknown |

**Not covered:** the boss kits' hand-written timings (`BossMoves.cs`, `MonsterCombos.cs` — those carry their own
recipes and are not derived from the clip contact); the player's own timing classes, which the server already had
right and which do not touch monsters; the `.amd` loader; the actor's per-animation override table.

---

## 7. Where the working notes live

`Agents/docs/re/boss-wave-2026-12-03/phase4-ai-combat/` — `timing-rule.md` (the long form with the raw readings),
`names.jsonl` (the proposed names: the 20 monster action vtables), `disputes.jsonl` (two names the address index
carries wrongly), `run.json` (the binary's identity), `ingest-report.md` (the ingest tool's verdict on the ledger),
`action_animations_probe.py`, `make_names_ledger.py` and `probe_monster_clocks.py` (the probes, so every number can be
re-measured).
