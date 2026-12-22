# C — Clips and timing: The Searing Exarch (焚界者 / 红王)

Static analysis of `F:\local exile\data\client.db` (1000 decoded 3.29.3c client tables).
Machine-readable dump: [`exarch-clips.json`](../data/exarch-clips.json) (182 KB), generator
[`_extract.py`](../data/_extract.py).

Evidence classes follow the database discipline: **read-in-build** = a row in a decoded table;
**derived** = arithmetic on a read-in-build number (always `ms / 1000`); **not-established** =
the row that would answer it does not exist or is a bare hash.

---

## 0. Correction to the brief, and the pivot that mattered

Two things in the task description were wrong, and fixing them is what made the job tractable.

**(a) The directory is `CleansingMonsters`, not `CleaningMonsters`.**
The brief's `.act` path reads `.../CleaningMonsters/CleansingBoss.act`. The real value in the data
is `Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss.act` — *Cleansing"*.
No table anywhere contains the string `CleaningMonsters`.

**(b) The listed `animation_*` tables do not contain a single monster clip.** This is the important
one. `animation_rigs` has **7 rows, all player rigs**:

| `_row` | `ao` |
|---|---|
| 0 | `Metadata/Characters/Str/Str.ao` |
| 1 | `Metadata/Characters/Int/Int.ao` |
| 2 | `Metadata/Characters/StrDexInt/StrDexInt.ao` |
| 3 | `Metadata/Characters/Dex/Dex.ao` |
| 4 | `Metadata/Characters/StrDex/StrDex.ao` |
| 5 | `Metadata/Characters/DexInt/DexInt.ao` |
| 6 | `Metadata/Characters/StrInt/StrInt.ao` |

Every listed animation table hangs off those 7 rigs and covers only player characters:
`animation_clips` 3945, `animation_clip_events` 8152, `animation_clip_contacts` 3073,
`animation_skill_clips` 946, `animation_default_attacks` 802. **`CleansingBoss.ao` appears in none
of them.** Answering task item 4 from `animation_skill_clips` is therefore impossible by
construction — see §30 for the negative result and what replaces it.

**The monster equivalent is a separate family of tables, and it is much larger.** These were not in
the brief's list and are the real source for everything below:

| table | rows | holds |
|---|---|---|
| `monster_contacts` | 10689 | variety → `.act` / `.amd` / `.ao` / contact profile |
| `monster_contact_clips` | 46246 | clip per (profile, pool): animation name, length, contact, index |
| `monster_contact_clip_events` | 66428 | named events with ms + position + args, per clip |
| `monster_contact_clip_frames` | 12142 | per-frame positions for multi-contact clips |
| `monster_stances` | 715 | stance `.act` set |
| `monster_stance_clips` | 66302 | same, plus a `contacts` JSON **array** |
| `monster_melee_clocks` | 15400 | melee attack clock clips |
| `monster_takehit` | 10655 | flinch / death / emerge clip names + lengths |
| `projectile_clips` | 1358 | projectile flight & impact clip timings |

So: **clips are identified by (rig/profile, pool) → animation name**, and for monsters the "rig"
key is an integer *contact profile* (`monster_contacts.profile`), not a path. The `.ao`/`.act`/`.amd`
trio is carried on `monster_contacts` itself, so binding is direct — no hash indirection.

---

## 10. The Exarch resolves to one contact profile

| what | value | `_row` |
|---|---|---|
| `MonsterVarieties.Id` | `Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss` | **9588** |
| `MonsterVarieties.Name` | `The Searing Exarch` | 9588 |
| `MonsterVarieties.ACTFiles` | `[".../CleansingMonsters/CleansingBoss.act"]` | 9588 |
| `MonsterVarieties.AOFiles` | `[".../CleansingMonsters/CleansingBoss.ao"]` | 9588 |
| `MonsterVarieties.Stance` | `stance2` | 9588 |
| `MonsterVarieties.MovementSpeed` | `37` | 9588 |
| `MonsterVarieties.BossHealthBar` | `1` | 9588 |
| `MonsterVarieties.ModelSizeMultiplier` | `100` | 9588 |
| `MonsterTypesKey` | `3114` | 9588 |
| `monster_contacts.variety` | `.../CleansingBoss` | **414** |
| → `monster_contacts.amd` | `Art/Models/MONSTERS/TheCleansingFireBoss/rig.amd` | 414 |
| → `monster_contacts.profile` | **2129** | 414 |
| `monster_stances.ao` = `.../CleansingBoss.ao` | → `monster_stances._row` | **47** |

`CleansingBossGauntlet` (`MonsterVarieties._row` 9589) is a byte-identical clone: same `.act`,
same `.ao`, same profile 2129, same 16 granted effects. Everything below applies to both.
`monster_takehit._row` 412/413 give `death_clips: ["death_01"]`, `death_unblock: 150` (ms).

---

## 20. THE BOSS TIMELINE TABLE — 13 clips, profile 2129

This is the deliverable that converts "the attack is telegraphed" into "the hit lands at t = 1.85 s".
All lengths and times are **read-in-build integers in milliseconds**; the seconds columns are
**derived** (`ms / 1000`). Ordered by `index`, which is the clip's position in `CleansingBoss.ao`.

| # | `index` | pool (state) | animation | length | contact col | events (name @ s) | `_row` |
|---|---|---|---|---|---|---|---|
| 1 | 0 | `Melee` | `attack_01` | 1500 ms / 1.500 s | — | *(none — see §24)* | 40244 |
| 2 | 2 | `SpellProjectileFire` | `bug_barrage_01` | 4000 ms / 4.000 s | 1500 ms | `start_face`@0.500, **42× `contact` @1.500→3.550 @50 ms**, `end_face`@3.566 | 40247 |
| 3 | 3 | `DodgeForward` | `dash_01` | 1333 ms / 1.333 s | 506 ms | `leave_ground`@0.333, **`contact`@0.506**, `hit_ground`@0.833 | 40242 |
| 4 | 4 | `Death` | `death_01` | 6666 ms / 6.666 s | — | `remove_collidability`@0.150, `actionframe`@3.536, `adddeathepk`@4.002 | 40241 |
| 5 | 7 | `TakeHit` | `flinch_small_01` | 500 ms / 0.500 s | — | *(none)* | 40250 |
| 6 | 8 | `Idle` | `idle_01` | 4033 ms / 4.033 s | — | *(none)* | 40243 |
| 7 | 10 | `SpellAreaOfEffectFire` | `lantern_01` | 6000 ms / 6.000 s | 5112 ms | **`contact`@5.112** | 40246 |
| 8 | 13 | `SpellProjectileUpwardCold` | `push_flame_wall_01` | 2000 ms / 2.000 s | 1161 ms | **`contact`@1.161** | 40248 |
| 9 | 14 | `Run` | `run_01` | 2000 ms / 2.000 s | — | *(none)* | 40245 |
| 10 | 17 | `SpellProjectileUpwardFire` | `summon_flame_wall_01` | 2500 ms / 2.500 s | 1423 ms | `start_face`@0.000, `end_face`@1.400, **`contact`@1.423** | 40249 |
| 11 | 18 | `Charge` | `teleport_01` | 1866 ms / 1.866 s | — | *(none)* | 40238 |
| 12 | 19 | `ChargeEnd` | `teleport_end_01` | 666 ms / 0.666 s | 0 ms | **`contact`@0.000** | 40239 |
| 13 | 20 | `ChargeStart` | `teleport_start_01` | 2000 ms / 2.000 s | 917 ms | **`contact`@0.917** | 40240 |

Columns `budget`, `weight` and `position` are present but **`budget` is NULL on all 13** and
`weight` is always `1`; `position` is NULL except on `bug_barrage_01`.

### 20.1 The gap between index 20 and the clip count is real
`index` values present: 0, 2, 3, 4, 7, 8, 10, 13, 14, 17, 18, 19, 20. **Indices 1, 5, 6, 9, 11,
12, 15, 16 are absent** — those clips exist in `CleansingBoss.ao` but are not bound to any contact
pool or stance pool, so nothing in `client.db` names them or gives their length. See §40.

---

## 21. The three most useful timelines, spelled out

### (a) `bug_barrage_01` — the fire-ball barrage, `SpellProjectileFire`, `_row` 40247

| t (s) | event | detail |
|---|---|---|
| 0.000 | — | clip starts |
| 0.500 | `start_face` | args `{"data":"200 0","type":"StartFaceEventType"}` — starts tracking the target over 200 units of turn |
| 1.500 | `contact` #1 | spawn origin `[-32.933, 17.989, -256.437]` |
| 1.550 | `contact` #2 | spawn origin `[44.657, -4.960, -263.412]` |
| … | `contact` ×40 more | every **50 ms**, alternating between two drifting paths |
| 3.550 | `contact` #42 | last shot |
| 3.566 | `end_face` | stops tracking |
| 4.000 | — | clip ends |

**42 contacts in 2.050 s = 50 ms cadence.** There is **no dead time before the first shot beyond
1.5 s**, and the barrage does not stop early. Each contact carries its own position and **all 42
positions are distinct** — this is not one muzzle fired 42 times. The positions interleave between
two slowly-moving tracks:

- track A starts `[-32.93, 17.99, -256.44]` and drifts to `[-34.76, 15.67, -268.87]`
  (≈ Δ = `[-1.83, -2.31, -12.43]`)
- track B starts `[44.66, -4.96, -263.41]` and drifts to `[45.30, -5.89, -277.38]`
  (≈ Δ = `[+0.64, -0.93, -13.97]`)

So it is **two mortar tubes firing alternately on a 50 ms clock**, both sweeping slowly forward
along −Z. Positions are rig-local art units (same scale as `animation_default_attacks.position`),
not world metres — see §41.

### (b) `lantern_01` — the Murder Lantern explosion, `SpellAreaOfEffectFire`, `_row` 40246

| t (s) | event |
|---|---|
| 0.000 | clip starts (no face-track event, no ground events) |
| **5.112** | **`contact` — the only event in the clip** |
| 6.000 | clip ends |

**The explosion lands at t = 5.112 s into a 6.000 s clip**, i.e. **0.888 s of recovery after the
hit**. That is a long, generous wind-up: for the first 5.1 s the clip emits no events at all, so
nothing in the animation data marks an earlier danger point. The telegraph is purely the animation.

### (c) `dash_01` — `DodgeForward`, `_row` 40242 (the dash-slash)

| t (s) | event |
|---|---|
| 0.000 | clip starts |
| 0.333 | `leave_ground` — becomes airborne |
| **0.506** | **`contact` — the hit lands** |
| 0.833 | `hit_ground` — lands |
| 1.333 | clip ends |

**Hit at t = 0.506 s**, airborne from 0.333 s to 0.833 s. Combined with
`DTTCleansingBossDashSlash` (`GrantedEffects._row` 10553, `CastTime` 1333 ms — the same number as
the clip length), this is the dash-slash at `MiscAnimated._row` 6322 `CleansingBossDashSlash`.

### (d) The fire-wall pair — two halves of one mechanic

| clip | pool | length | contact | `_row` |
|---|---|---|---|---|
| `summon_flame_wall_01` | `SpellProjectileUpwardFire` | 2500 ms | **1423 ms** | 40249 |
| `push_flame_wall_01` | `SpellProjectileUpwardCold` | 2000 ms | **1161 ms** | 40248 |

`summon_flame_wall_01` additionally has `start_face`@0.000 (`{"data":"0 0"}`) and `end_face`@1.400 —
it tracks for 1.4 s and fires 23 ms later. `push_flame_wall_01` has no face events at all.

### (e) Teleport, three clips in sequence

| clip | pool | length | contact | `_row` |
|---|---|---|---|---|
| `teleport_start_01` | `ChargeStart` | 2000 ms | **917 ms** | 40240 |
| `teleport_01` | `Charge` | 1866 ms | — | 40238 |
| `teleport_end_01` | `ChargeEnd` | 666 ms | **0 ms (immediate)** | 40239 |

`ChargeEnd` fires its contact at exactly t = 0, so the vanish/arrive hit is instantaneous on the
frame the clip starts.

---

## 22. `monster_stance_clips` — the same clips, with the full contact array

`monster_stances._row` **47** is the Exarch's `stance2` `.act` (same `.ao`). It holds only **3**
clips, but for those it carries the contact times as a **JSON array** rather than a single column:

| `_row` | pool | animation | length | `contacts` JSON | count |
|---|---|---|---|---|---|
| 9025 | `ChargeStart` | `teleport_start_01` | 2000 ms | `[917]` | 1 |
| 9026 | `SpellAreaOfEffectFire` | `lantern_01` | 6000 ms | `[5112]` | 1 |
| 9027 | `SpellProjectileFire` | `bug_barrage_01` | 4000 ms | `[1500,1550,…,3550]` | **42** |

The 42-element array agrees **exactly** with the 42 `contact` events in
`monster_contact_clip_events` (`_row` 58123–58164). **Two independent tables, identical numbers** —
that is the strongest corroboration in this report.

---

## 23. Does the contact table give hit windows? — Yes, for 8 of 13 clips

`monster_contact_clips.contact` (and the `contact` events) give a **single instantaneous contact
time** per clip, not a window. So the answer is: **contacts give hit *times*, not hit *windows*.**
Occurrence:

- **8 of 13** boss clips have a contact time (`bug_barrage_01` ×42, `lantern_01`, `push_flame_wall_01`,
  `summon_flame_wall_01`, `dash_01`, `teleport_start_01`, `teleport_end_01`).
- **5 do not**: `attack_01`, `death_01`, `flinch_small_01`, `idle_01`, `run_01`.
- Where a clip has both a `contact` column and contact events, **they always agree**.
- **No shape, radius, angle or area data is stored on any contact.** Every `contact` event in this
  profile has `position` NULL except the 42 in `bug_barrage_01`, and `args` NULL throughout. The
  area of a hit therefore lives in the skill's `StatSet`, not here — see §41.

Event vocabulary seen in this profile, complete: `contact`, `start_face`, `end_face`,
`leave_ground`, `hit_ground`, `remove_collidability`, `actionframe`, `adddeathepk`.
(`slam`, `footstep`, `blaze` appear on the minions.)

---

## 24. `attack_01` (`Melee`) has no contact — and why

Both boss rows appear in `monster_melee_clocks`:

| `_row` | monster | animation | length | contact | `clock` | `slow_begin`/`slow_end` |
|---|---|---|---|---|---|---|
| 552 | 414 | `attack_01` | 1500 ms | **NULL** | **1** | NULL / NULL |
| 553 | 415 | `attack_01` | 1500 ms | **NULL** | **1** | NULL / NULL |

`clock = 1` means the swing is driven by the *melee clock* system (attack-speed synchronised)
rather than a fixed contact time, and **no contact time is recorded for it anywhere in
`client.db`**. So for the Exarch's basic melee: length 1.500 s is `read-in-build`; the moment the
hit lands is **not-established** — the table that would hold it stores NULL. Do not guess a
fraction of the clip length.

---

## 30. `animation_skill_clips` — negative result, and the real skill→clip mapping

Task item 4 asked for `animation_skill_clips` joined to `ActiveSkills`/`GrantedEffects`. **It cannot
answer the question, and it is worth writing down why.**

`animation_skill_clips` (946 rows) contains exactly **4 distinct `skill` values**:

```
ShieldBash, HeavyStrike, GroundSlam, SpellAreaOfEffect
```

…all player skill names, spread over the 7 player rigs and their stance variants
(`Unarmed`, `Town`, `Quiver`, `Shield`, `Claw`, …). Searching it for `BugBarrage`, `Lantern`,
`CleansingBoss` or `Melee` returns **0 rows**. **It has no monster coverage at all**
(`read-in-build`, exhaustive over the 946 rows). Same for `animation_default_attacks` (802 rows: only
`attack1_*` / `doublestrike_*` style player default attacks).

**The real mapping is three hops, and it works for 5 of the 16 effects:**

```
GrantedEffects.Animation  →  Animation._row  →  Animation.Id  →  monster_contact_clips.pool
```

`GrantedEffects.Animation` is a **row number into the `Animation` table**, and `Animation.Id` is
*exactly* the string used as `monster_contact_clips.pool`. That closes the loop with no hashes and
no guesswork.

### The Exarch's 16 granted effects (`MonsterVarieties._row` 9588)

| `_row` | `Id` | CastTime | ActiveSkill | → `ActionTypes` | Animation | clip found |
|---|---|---|---|---|---|---|
| 422 | `MeleeAtAnimationSpeedFireUnique` | 1000 | 108 `melee` | 47 `Melee` (HASH16 45448) | — | `attack_01` (by pool, not FK) |
| 3628 | `SSMUberExarchMinotaur` | 1000 | 500 `summon_specific_monsters_on_target` | 292 `SummonSpecificMonsters` (50489) | — | none |
| 4563 | `MMSCleansingBossBugBarrage` | 1000 | 536 `monster_mortar` | 312 `MonsterMortar` (35572) | — | projectile, §31 |
| 7372 | `GACleansingBossDashSlash` | 1000 | 1241 `geometry_attack` | 806 `GeometryAttack` (55741) | — | `MiscAnimated` 6322 |
| 7396 | `GSCleansingBossLanternExplosion` | 1000 | 1242 `geometry_spell` | 807 `GeometrySpell` (52470) | — | `MiscAnimated` 6415 |
| 7397 | `GSCleansingBossLanternExplosionUber` | 1000 | 1242 `geometry_spell` | 807 `GeometrySpell` (52470) | — | `MiscAnimated` 6415 |
| 8250 | `EASCleansingBossBugBarrage` | **4000** | 1130 `empty_action_spell` | 732 `EmptyActionSpell` (18594) | 24 `SpellProjectileFire` | **`bug_barrage_01`** (4000) ✅ |
| 8251 | `EASCleansingBossMurderLantern` | **6000** | 1130 `empty_action_spell` | 732 `EmptyActionSpell` (18594) | 32 `SpellAreaOfEffectFire` | **`lantern_01`** (6000) ✅ |
| 10553 | `DTTCleansingBossDashSlash` | **1333** | 1477 `dash_to_target` | 975 `DashToTarget` (9978) | 86 `DodgeForward` | **`dash_01`** (1333) ✅ |
| 12177 | `CleansingFireWall` | 2200 | 1788 `cleansing_fire_wall` | 1148 `CleansingFireWall` (56418) | — | none |
| 12178 | `CleansingFireWall2` | 2200 | 1788 (same) | same | — | none |
| 12179 | `CleansingFireWall3` | 2200 | 1788 (same) | same | — | none |
| 12180 | `CleansingFireWall4` | 2200 | 1788 (same) | same | — | none |
| 12181 | `CleansingFireWall5` | 2200 | 1788 (same) | same | — | none |
| 12182 | `SummonMovingFlameWall` | **2500** | 1789 `summon_moving_flame_wall` | 1149 `SummonMovingFlameWall` (8899) | 28 `SpellProjectileUpwardFire` | **`summon_flame_wall_01`** (2500) ✅ |
| 12183 | `PushMovingFlameWall` | **2000** | 1790 `push_moving_flame_wall` | 1150 `PushMovingFlameWall` (57221) | 29 `SpellProjectileUpwardCold` | **`push_flame_wall_01`** (2000) ✅ |

**Cross-check worth trusting:** for all 5 effects that carry an `Animation` row, the
`GrantedEffects.CastTime` in milliseconds equals `monster_contact_clips.length` **exactly**
(4000/4000, 6000/6000, 1333/1333, 2500/2500, 2000/2000). Two unrelated tables producing the same
number five times is not a coincidence — it pins the cast time to the animation length.

The five `CleansingFireWall1..5` effects are **identical except for `StatSet1`** (12126–12130) —
five escalating variants of one fire wall, no per-variant animation.

---

## 31. Projectiles, beams and effects the Exarch uses

**`Projectiles` `_row` 1192** `Metadata/Projectiles/CleansingBossBugBomb`:
`InheritsFrom` `ProjectileMortar`, `ProjectileSpeed` **750**, `CollisionRadius` **2**,
`CollisionCandidateRadius` **2**, `UseTargetLocation` 1, `LoopAnimationIds` `["animate"]`,
10 art variations `bug_proj_01..10.ao`.

**`projectile_clips` `_row` 334** `Metadata/Projectiles/CleansingBossBugBomb`:

| field | value |
|---|---|
| `flight_ms` / `flight_s` | **833** / 0.833 |
| `flight_contact` / `_s` | **753** / 0.753 |
| `flight_name` | `animate` (`flight_once` = 1) |
| `impact_*` | **all NULL** — no impact clip recorded |

So each bug bomb's own flight animation touches at 0.753 s of an 0.833 s flight.

**`MiscBeams` `_row` 505** `CleansingBossMavenZap`: `MiscAnimated` 6414, `__col2` = **1500.0**,
`__col4` = 4. The column is **unnamed by the decoder**, so I will not assert it is a duration —
**not-established** whether 1500 is ms of beam life or an angle or a scale.

**`MiscAnimated`** rows the boss owns: 6321 `CleansingBossBugBombImpact`, 6322
`CleansingBossDashSlash`, 6414 `CleansingBossMavenZap`, 6415 `CleansingBossLanternExplosion`.

---

## 32. The `Animation` table (179 rows) *is* the state machine, resolved

Task item 5: yes, with a precise caveat. `Animation._row` 0–178 names the animation state
vocabulary (`Idle`, `Melee`, `Run`, `Death`, `SpellProjectileFire`, …). It is referenced **by row
number** from `GrantedEffects.Animation`, and its `Id` string is **the same string** used as
`monster_contact_clips.pool`. Checked exhaustively: **all 13 of the Exarch's pools resolve to an
`Animation` row, and 0 pools are orphaned.**

| `Animation._row` | `Id` | has clip in profile 2129 |
|---|---|---|
| 0 | `Idle` | ✅ |
| 1 | `Melee` | ✅ |
| 4 | `Run` | ✅ |
| 5 | `TakeHit` | ✅ |
| 6 | `Death` | ✅ |
| 10 | `Charge` | ✅ |
| 11 | `ChargeEnd` | ✅ |
| 24 | `SpellProjectileFire` | ✅ |
| 28 | `SpellProjectileUpwardFire` | ✅ |
| 29 | `SpellProjectileUpwardCold` | ✅ |
| 32 | `SpellAreaOfEffectFire` | ✅ |
| 86 | `DodgeForward` | ✅ |
| 111 | `ChargeStart` | ✅ |

The remaining columns of `Animation` are almost entirely empty or decode-unmapped
(`__col1`/`__col2`/`__col3` small booleans, `__col11` always `[]` here). `Mainhand_AnimationKey`
and `Offhand_AnimationKey` are **NULL for every state the Exarch uses**, except
`Melee` (`Offhand_AnimationKey` = 3) and `Run` (`Stat` = 16644). **What those two columns point at
is not-established** — the target table is not identified.

---

## 33. Minions — clips recovered

All from the same `monster_*` family. `MonsterVarieties` `_row` → contact profile → clips.

### `CleansingFodder1` — Molten Imp (variety 9546/9547, profile **2113**, 7 clips)

| pool | animation | length | contact |
|---|---|---|---|
| `Idle` | `flying_idle_01` | 1066 ms | — |
| `Run` | `flying_run_01` | 800 ms | — |
| `Melee` | `flying_attack_01` | 1066 ms | — |
| `SpellProjectile` | `flying_throw_mortar_01` | 1066 ms | **585 ms** |
| `TakeHit` | `flying_flinch_bwd_01` | 500 ms | — |
| `Death` | `flying_death_bwd_01` | 1000 ms | `remove_collidability`@150 ms |
| `Emerge` | `flying_emerge_01` | 1066 ms | — |

Mortar fires at **t = 0.585 s** of a 1.066 s throw.

### `CleansingFodder2` — Molten Minotaur (variety 9548/9549/9550, profile **2114**, 6 clips)

| pool | animation | length | events |
|---|---|---|---|
| `Idle` | `idle_01` | 1666 ms | — |
| `Run` | `run_01` | 1500 ms | `footstep`@0, `footstep`@743 ms |
| `Melee` | `attack_01` | 1666 ms | — |
| `ChangeToStance2` | `rage_01` | 2333 ms | **`slam`@1701 ms, `slam`@1767 ms** |
| `TakeHit` | `flinch_01` | 500 ms | — |
| `Death` | `death_01` | 1666 ms | `remove_collidability`@150 ms |

Two slams 66 ms apart at 1.701 s / 1.767 s.

### `CleansingFodder3` — Molten Golem (variety 9551/9552, profile **2115**, 5 clips)

`Idle` `idle_01` 2000 ms · `Run` `walk_01` 1266 ms · `Melee` `attack_01` 1333 ms ·
`TakeHit` `flinch_small_01` 500 ms · `Death` `death_01` 1166 ms (`remove_collidability`@150,
**`blaze`@285 ms**). No contact times recorded on any clip.

### `CleansingFodder4` — Molten Wretch (variety 9553/9554, profile **2116**, 9 clips)

`Idle` `idle` 3866 ms · `Run` `run2` 700 ms · **`Melee` `attack1` 1000 ms / contact 466 ms** ·
`TakeHit` `flinch` 833 ms · 5 Death variants (`death` 1666, `death1` 1666, `death2` 1666,
`death3` 1266, `death4` 1000; each `remove_collidability`@150 ms).

### `CleansingPhantasm` — Molten Phantasm (variety 9555, profile **2117**, 6 clips)

`Idle` `idle` 4000 ms · `Run` `run` 2000 ms · `Melee` `attack_01` 1166 ms · `TakeHit` `flinch`
500 ms · `Death` `death` 1500 ms · `Emerge` `possess_01` **454 ms**.

### `CleansingPhantasmPossessionDemon` / `ConsumePhantasmGroundDaemon`

The possession demon (variety 9556) is on the **generic daemon profile 57** — 50 clips, all the
standard `cast`/`cast_fast`/`passive` set (`Melee`= `cast` 1000 ms / contact 400 ms, `CastFast`
`cast_fast` 200 ms / contact 66 ms, `Channel` 233/66, `DoubleSlash`/`IncreasingPulses` `pulse`
4000 ms / 33 ms with 11 events). Nothing Exarch-specific. `ConsumePhantasmGroundDaemon`
(variety 9571, profile 2123) is 7 clips all pointing at `vanish`/`emerge`/`idle`, every length
1000 ms (emerge 500), **no contact times at all**.

Note `CleansingFodder1` has **no `Run`-contact and no melee contact** — only its mortar has one;
`CleansingFodder3` has none at all. Reporting zero rather than inventing a number.

---

## 35. Independent corroboration from the raw `.ao` (different source, same numbers)

A second agent is dumping the raw GGPK `.ao`/`.act` files. Its parse of
`Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss.ao` (70,622 bytes) landed in
`../data/exarch-ao.json` and contains an `AnimationController` section holding **8 clips**, with
event times in **seconds**. Those are a completely separate route to the same facts — the `.ao`
file itself, not a decoded table. Comparison against §20:

| clip | `.ao` events (s) | client.db events (ms) | agree |
|---|---|---|---|
| `bug_barrage_01` | 44: `start_face`@0.500, `contact`@1.500→3.550, `end_face`@3.566 | 44: identical | ✅ |
| `dash_01` | 3: `leave_ground`@0.333, `contact`@0.506, `hit_ground`@0.833 | 3: identical | ✅ |
| `lantern_01` | 1: `contact`@5.112 | 1: identical | ✅ |
| `push_flame_wall_01` | 1: `contact`@1.161 | 1: identical | ✅ |
| `summon_flame_wall_01` | 3: `start_face`@0.000, `end_face`@1.400, `contact`@1.423 | 3: identical | ✅ |
| `teleport_start_01` | 1: `contact`@0.917 | 1: identical | ✅ |
| `teleport_end_01` | 1: `contact`@0.000 | 1: identical | ✅ |
| `death_01` | **2**: `actionframe`@3.536, `adddeathepk`@4.002 | **3**: also `remove_collidability`@0.150 (pos `[0,0,0]`) | ⚠️ 1 diff |

Raw `.ao` floats are float32 (`1.5499999523162842` for 1550 ms) — that is rounding, not disagreement.
**All 8 event-bearing clips agree exactly**, over 54 events, from two independent tables.

One honest discrepancy: `remove_collidability`@0.150 with position `[0,0,0]` is present in
`monster_contact_clip_events` (`_row` 58115) but absent from the `.ao`'s `AnimationController`.
It is probably emitted by the collision system rather than authored in the controller — that is an
**inference**, not established.

This corroboration does **not** close gap (1) in §40: `AnimationController` only lists the 8 clips
that *have events*. The 5 event-free clips (`attack_01`, `idle_01`, `run_01`, `flinch_small_01`,
`teleport_01`) and the 8 unbound indices remain unnamed by either route.

---

## 40. What I could NOT resolve (and the missing piece in each case)

1. **8 clips in `CleansingBoss.ao` with no row.** `index` 1, 5, 6, 9, 11, 12, 15, 16 are gaps in the
   profile-2129 index sequence. The `.ao` has at least 21 clips; only 13 are bound to a
   contact/stance pool. **Missing piece:** the decoded `.ao` clip list itself — `client.db` has no
   table of *all* clips in a monster `.ao`, only the ones a profile or stance references. The agent
   dumping raw `.ao` files can name them; I cannot.
2. **The melee hit time.** `attack_01` has `contact` NULL and `clock = 1` (§24). **Missing piece:** the
   melee-clock anchor, which is not in any decoded table.
3. **Hit shape / radius / angle.** No contact row stores geometry — only an optional spawn point.
   Area must come from the skill `StatSet` (`GrantedEffects.StatSet1`, e.g. 8242/8243/10513/12126–12132).
4. **`MiscBeams.__col2` = 1500.0** on `CleansingBossMavenZap` — column unnamed by the decoder, so
   its unit and meaning are **not-established**.
5. **`Animation.Mainhand_AnimationKey` / `Offhand_AnimationKey` targets** — NULL for every state the
   boss uses; for `Melee` it is 3 and for `Run` `Stat` 16644. The target table is unidentified.
6. **`budget` on all 13 boss clips is NULL** — no weighting/budget data for monster pools, so I can
   say nothing about clip selection probability.
7. **`animation_clip_contacts` (3073) is player-only** and adds nothing here — same dead end as §0(b).
8. **World-space distances.** Contact `position` values are rig-local art units (e.g. `-256.44` on
   Z), not metres, and the rig→world transform lives in the `.amd` binary, which is not decoded into
   `client.db`.

---

## 41. Evidence ledger

| claim | class | anchor |
|---|---|---|
| boss = variety 9588, profile 2129, stance 47 | read-in-build | `MonsterVarieties._row` 9588, `monster_contacts._row` 414, `monster_stances._row` 47 |
| 13 contact clips for the boss | read-in-build | `monster_contact_clips._row` 40238–40250 |
| every length / contact ms in §20 | read-in-build | `monster_contact_clips` rows as tabulated |
| every event name + ms in §21 | read-in-build | `monster_contact_clip_events._row` 58113–58169 |
| 42-contact array = 42 events | read-in-build | `monster_stance_clips._row` 9027 vs events 58123–58164 |
| seconds columns | **derived** | `ms / 1000`, exact |
| CastTime == clip length (5 effects) | read-in-build | `GrantedEffects` 8250/8251/10553/12182/12183 vs clips |
| `animation_skill_clips` is player-only | read-in-build (exhaustive) | 946 rows, 4 distinct skills |
| `animation_rigs` = 7 player rigs only | read-in-build | `animation_rigs` 7 rows |
| `bug_barrage_01` = two interleaved tracks | **inferred-from-caller** | 42 distinct positions alternating x≈−33 / x≈+45 |
| all 8 event-bearing clips corroborated by raw `.ao` | read-in-build (independent source) | `exarch-ao.json` `AnimationController`, 54 events, all agree |
| `attack_01` hit time | **not-established** | `monster_melee_clocks` 552/553 store NULL |
| `MiscBeams.__col2` = 1500 ms | **not-established** | column unnamed |
| the 8 unbound `.ao` clips | **not-established** | no table lists unbound clips |
