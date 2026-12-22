# E — The Searing Exarch: action classes, constants and the wire

Build **3.29.3c / 327984**. Read-only pass over `F:/LxClient/Game.patched.exe` (bytes read
straight from the PE), `data/decomp.db`, `data/re.db` and `data/client.db`. Nothing under
`data/*.db` or `sql/` was written.

Companion to `D-actions.md` (the method) and `atlas-boss-wave-2026-12-04/notes/H-actions-eater.md`
(the other boss). This note owns: **which action classes the Exarch uses, what each one
constructs, what it hardcodes, what arrives over the wire, and whether the client decides
anything about the fight.**

Evidence tags: `read-in-disassembler` (I read the instructions at the cited VA; anchor bytes
given), `read-in-build` (a client table row), `inferred-from-caller`, `not-established`.

---

## 0. The one-line answer

**The Exarch is the first Eldritch boss in this database with classes of its own.** Three
`ActionTypes` rows exist for him and nothing else — `CleansingFireWall` (row 1148, `0xdc62`),
`SummonMovingFlameWall` (1149, `0x22c3`) and `PushMovingFlameWall` (1150, `0xdf85`) — and they
behave completely differently from one another: the first carries a **six-state wall-placement
machine with two stat-derived timers and a hard requirement of exactly eight markers**, the
second carries a **table-derived float and a per-frame path evaluator plus a fully documented
packet**, and the third **carries nothing at all** — it is not merely a thin wrapper, it uses the
base action vtable verbatim, so a `PushMovingFlameWall` skill and a `SummonSpecificMonsters`
skill construct byte-identical objects.

Seven further classes are generic wrappers whose only Exarch-specific content is their
`ActionType` hash. `GeometryAttack`, `GeometrySpell` and `MonsterMortar` in fact read **one stat
key (`0x1921`) as a `.dat` row index** — the first data→code bridge this wave found that names
its own table.

**No skill geometry is hardcoded.** Every radius, count, angle and duration the fight uses
arrives as a `.dat` row, a stat value, or a server packet.

---

## 1. The chain, resolved (read-in-build)

`GrantedEffects._row` → `GrantedEffects.ActiveSkill` (`_row` into `ActiveSkills`) →
`ActiveSkills.ActionType` (`_row` into `ActionTypes`, **not** `ActionTypes.Id`) → `ActionTypes.HASH16`
→ constructor.

All sixteen granted effects, `data/client.db`:

| GE `_row` | `GrantedEffects.Id` | CastTime | ActiveSkills `_row` / `Id` | AT `_row` | `ActionTypes.Id` | HASH16 |
|---|---|---|---|---|---|---|
| 422 | `MeleeAtAnimationSpeedFireUnique` | 1000 | 108 `melee` | 47 | `Melee` | `0xb188` |
| 3628 | `SSMUberExarchMinotaur` | 1000 | 500 `summon_specific_monsters_on_target` | 292 | `SummonSpecificMonsters` | `0xc539` |
| 4563 | `MMSCleansingBossBugBarrage` | 1000 | 536 `monster_mortar` | 312 | `MonsterMortar` | `0x8af4` |
| 7372 | `GACleansingBossDashSlash` | 1000 | 1241 `geometry_attack` | 806 | `GeometryAttack` | `0xd9bd` |
| 7396 | `GSCleansingBossLanternExplosion` | 1000 | 1242 `geometry_spell` | 807 | `GeometrySpell` | `0xccf6` |
| 7397 | `GSCleansingBossLanternExplosionUber` | 1000 | 1242 `geometry_spell` | 807 | `GeometrySpell` | `0xccf6` |
| 8250 | `EASCleansingBossBugBarrage` | **4000** | 1130 `empty_action_spell` | 732 | `EmptyActionSpell` | `0x48a2` |
| 8251 | `EASCleansingBossMurderLantern` | **6000** | 1130 `empty_action_spell` | 732 | `EmptyActionSpell` | `0x48a2` |
| 10553 | `DTTCleansingBossDashSlash` | **1333** | 1477 `dash_to_target` | 975 | `DashToTarget` | `0x26fa` |
| 12177 | `CleansingFireWall` | 2200 | 1788 `cleansing_fire_wall` | 1148 | **`CleansingFireWall`** | **`0xdc62`** |
| 12178–12181 | `CleansingFireWall2..5` | 2200 | 1788 | 1148 | `CleansingFireWall` | `0xdc62` |
| 12182 | `SummonMovingFlameWall` | 2500 | 1789 `summon_moving_flame_wall` | 1149 | **`SummonMovingFlameWall`** | **`0x22c3`** |
| 12183 | `PushMovingFlameWall` | 2000 | 1790 `push_moving_flame_wall` | 1150 | **`PushMovingFlameWall`** | **`0xdf85`** |

So the fight is built from **ten** action classes; the five `CleansingFireWall1..5` effects all
collapse onto one class. `ActiveSkills.AIFile` is **empty** on every one of these rows.

`MonsterVarieties` 9588 (`Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss`) owns
the fight; it names no action class itself.

---

## 2. Every anchor, byte-exact

Each anchor is the `mov edx, <HASH16>` instruction; the bytes were read from
`F:/LxClient/Game.patched.exe` in this session. **The anchor's enclosing `.pdata` function is the
constructor** (`.pdata` boundaries from `scripts/re/static/xdata.py`).

| action | HASH16 | anchor VA | bytes | enclosing function | size |
|---|---|---|---|---|---|
| `Melee` | `0xb188` | `0x141acc82f` | `ba 88 b1 00 00` | `0x141acc820 .. 0x141acc887` | 103 B |
| `Melee` (2nd) | `0xb188` | `0x1419c065d` | `ba 88 b1 00 00` | `0x1419c0580 .. 0x1419c06ad` | 301 B |
| `Melee` (3rd) | `0xb188` | `0x1412cd331` | `ba 88 b1 00 00` | `0x1412cd250 .. 0x1412cd3df` | 399 B |
| `SummonSpecificMonsters` | `0xc539` | `0x1419b694d` | `ba 39 c5 00 00` | `0x1419b6870 .. 0x1419b698f` | 287 B |
| `MonsterMortar` | `0x8af4` | `0x141a1317e` | `ba f4 8a 00 00` | `0x141a13160 .. 0x141a1329c` | 316 B |
| `GeometryAttack` | `0xd9bd` | `0x1412d3ed9` | `ba bd d9 00 00` | `0x1412d3e10 .. 0x1412d400f` | 511 B |
| `GeometrySpell` | `0xccf6` | `0x141514b30` | `ba f6 cc 00 00` | `0x141514b10 .. 0x141514c5f` | 335 B |
| `EmptyActionSpell` | `0x48a2` | `0x1419bf18d` | `ba a2 48 00 00` | `0x1419bf0b0 .. 0x1419bf1cf` | 287 B |
| `DashToTarget` | `0x26fa` | `0x141b95210` | `ba fa 26 00 00` | `0x141b95200 .. 0x141b9529b` | 155 B |
| **`CleansingFireWall`** | `0xdc62` | `0x141a3e46a` | `ba 62 dc 00 00` | `0x141a3e440 .. 0x141a3e80a` | 970 B |
| **`SummonMovingFlameWall`** | `0x22c3` | `0x1412cfb97` | `ba c3 22 00 00` | `0x1412cfac0 .. 0x1412cfca8` | 488 B |
| **`PushMovingFlameWall`** | `0xdf85` | `0x141276f8d` | `ba 85 df 00 00` | `0x141276eb0 .. 0x141276fcf` | 287 B |

`action.GeometryAttack` has **no** `resource_link` row in `re.db`; its constructor was found by
scanning `.text` for `ba bd d9 00 00` (exactly **1** hit in the whole image) and taking the
enclosing `.pdata` function.

`Melee` has three anchors because three constructors share the one `ActionType`, as for the Eater.

### The `implemented-by` trap, restated

`resource_link.implemented-by.to_va` is **vtable slot 0** (the scalar deleting destructor), not the
constructor. Every row above was read at the *anchor's* enclosing function. For cross-checking,
each class's slot 0 was confirmed independently by dumping slot 0 of the vtable the constructor
writes:

| class | ctor | main vtable | slot 0 of that vtable | matches `re.db`? |
|---|---|---|---|---|
| `Melee` | `0x141acc820` | `0x14327d668` | `0x141243eb0` | yes |
| `SummonSpecificMonsters` | `0x1419b6870` | `0x14323e928` | `0x141242800` | yes |
| `MonsterMortar` | `0x141a13160` | `0x1432a9f28` | `0x141325010` | yes |
| `GeometryAttack` | `0x1412d3e10` | `0x1433fc928` | `0x1414c3c00` | no row exists |
| `GeometrySpell` | `0x141514b10` | `0x143444e98` | `0x141514ac0` | yes |
| `EmptyActionSpell` | `0x1419bf0b0` | `0x1434bbfc8` | `0x1419c6f60` | yes |
| `DashToTarget` | `0x141b95200` | `0x1433840f8` | `0x141420d70` | yes |
| `CleansingFireWall` | `0x141a3e440` | `0x1434e0c60` | `0x1414e38d0` | yes |
| `SummonMovingFlameWall` | `0x1412cfac0` | `0x1433e4e78` | `0x141493e20` | yes |
| `PushMovingFlameWall` | `0x141276eb0` | `0x14323e928` | `0x141242800` | yes |

Two of these vtables are **two-stage**: `GeometrySpell` writes `0x14353bc00` and then overwrites
it with `0x143444e98`; `GeometryAttack` writes `0x143559970` and then `0x1433fc928`. Both halves
share slot 0. `ClearAndReset`-style "final interface" pattern, same as the Eater's `GeometrySpell`.

**`PushMovingFlameWall` writes the base table `0x14323e928` — the same table `SummonSpecificMonsters`
writes.** Its vtable diff against that table is **empty for the first 163 slots** (see §4.10).

---

## 3. Object sizes, proven by the allocating factory

Every class's constructor is called on already-allocated memory; the size comes from the
allocating caller (`0x142c8cb50` = the per-thread heap malloc). Both callers of each ctor were
read:

| class | ctor | allocating factories | object size |
|---|---|---|---|
| `CleansingFireWall` | `0x141a3e440` | `0x1412caca0`, `0x1419be0a0` — both `FUN_142c8cb50(0x580, …)` | **`0x580`** |
| `MonsterMortar` | `0x141a13160` | `0x1412b2440` — `0x548`; `0x141b8c3b0` is the clone (no alloc) | **`0x548`** |
| `GeometrySpell` | `0x141514b10` | `0x14128cd10`, `0x14128cf00` — `0x4a8` | **`0x4a8`** |
| `GeometryAttack` | `0x1412d3e10` | inline in the ctor (`0x1412d3e10` allocates `0x4c8` before calling `0x141b58460`) | **`0x4c8`** |
| `SummonMovingFlameWall` | `0x1412cfac0` | inline in the ctor — `0x370` | **`0x370`** |
| `PushMovingFlameWall` | `0x141276eb0` | inline in the ctor — `0x318` | **`0x318`** |
| `SummonSpecificMonsters` | `0x1419b6870` | inline in the ctor — `0x318` | **`0x318`** |
| `EmptyActionSpell` | `0x1419bf0b0` | inline in the ctor — `0x348` | **`0x348`** |
| `DashToTarget` | `0x141b95200` | `0x14129c510`, `0x141999d30` — both `0x338` | **`0x338`** |
| `Melee` | `0x141acc820` | `0x1412cd460` — `0x530`; `0x1419c06b0` — `0x520` | **`0x520` / `0x530`** (two variants) |

`0x580` for `CleansingFireWall` is exactly consistent with the last field it writes (`+0x57c`,
4 bytes), and that is the strongest single proof that the ctor body was read to its end.

---

## 4. Per class

### 4.1 `CleansingFireWall` — `0x141a3e440` — **the one class with real logic**

`data/client.db` `CleansingFireWall` has **13** rows; all five `CleansingFireWall1..5` effects use
this one class, so the differences between them are data, not code.

**Constructor prologue** (`read-in-disassembler`, 0x141a3e46a):

```c
FUN_1419f13b0(this, 0xdc62, def, ctx);          /* 141a3e475, its own base, NOT 1419e9b10 */
*(this+0x000) = &PTR_FUN_1434e0c60;             /* 141a3e482 */
*(this+0x0a8) = &PTR_FUN_14323e408;             /* 141a3e48c  this-adjust */
*(this+0x310) = &guard_check_icall_14323fe00;   /* 141a3e49a */
*(this+0x318) = &guard_check_icall_14323f878;   /* 141a3e4a8 */
*(this+0x320) = &PTR_FUN_143241cf0;             /* 141a3e4b6 */
*(byte  *)(this+0x524) = 0;
vector_init(this+0x528, this+0x530, this+0x538);   /* 141a3e4c4: begin/end/cap = 0 */
*(qword *)(this+0x540) = 0;  *(qword *)(this+0x548) = 0;
*(dword *)(this+0x550) = 0;
*(dword *)(this+0x558) = 0xffffffff;               /* 141a3e4eb: "no previous segment" */
*(qword *)(this+0x55c) = 0;                        /* covers +0x55c and int/float +0x560 */
*(dword *)(this+0x564) = 0;
stat 0x3d5f  ->  float (this+0x568)                /* 141a3e518 / 141a3e532 */
*(qword *)(this+0x56c) = 0;  *(qword *)(this+0x574) = 0;  *(dword *)(this+0x57c) = 0;
if (size(this+0x528..0x530) < 8) resize(this+0x528, 8);    /* 141a3e54f: mov qword [rbp+0x68],8 ;
                                                             141a3e562: cmp rax,8 / jae skip */
collect objects via FUN_1401aff80(entity, &out, 0x2034ce26);
for each collected object o: push_back(this+0x528, o);
    this+0x550 += *(int*)(o+0x294);  this+0x554 += *(int*)(o+0x298);
if (any collected) { this+0x550 /= count; this+0x554 /= count; }
```

**Stat reads, byte-exact.** The value comes through the shared handle `FUN_141940aa0(entity,
entity->byte+0x174)` — the project already describes `0x141940aa0` as *"returns the shared handle
at one index of the +0x1b8 table"* — then `(*vtbl)(handle, key)`:

| key | site | transform | field |
|---|---|---|---|
| **`0x3d5f`** | `0x141a3e518` `ba 5f 3d 00 00` | `cvtdq2ps` then `divss [0x1436af378]` — that literal is exactly **1000.0f** | **float `+0x568`** (seconds) |
| **`0x3d5e`** | `0x141a3ebbe` `ba 5e 3d 00 00` | same `/1000.0` | **float `+0x564`** (seconds) |

The `/1000.0` divisor is the image's own float at `0x1436af378`, read and confirmed `== 1000.0`.
Both keys are **milliseconds in the data and seconds in the object** — any report quoting them
must say which.

**The eight-marker gate** (`read-in-disassembler`, slot 31 = `0x141a3e8f0`, 242 B):

```c
/* 141a3e900 */  rax = *(qword*)(this+0x530) - *(qword*)(this+0x528);
/* 141a3e90e */  rax &= 0xfffffffffffffff8;
/* 141a3e912 */  if (rax == 0x40)  { (*(vtbl + 0x790))(this); return; }   /* exactly 8 elements */
                 log event hash 0x5d2a9f65 with the wide string
                     "Not enough markers for Cleansing Fire Wall!"  (0x1434dfc00)
                 (*(vtbl + 0x460))(this);                                 /* abort the action */
```

**`0x40` = 64 = 8 × 8 bytes.** The wall refuses to start unless exactly **eight marker entities**
were collected at construction. That is a hardcoded count and the only one the fight's fire wall
has.

**FrameMove** — slot 35 = `0x141a3f060` (471 B) `(this, float dt)`. A six-state machine at
`+0x520` (`(int)this[0xa4]`) plus four float timers:

| state | what it does |
|---|---|
| any | `FUN_141babb20(this, dt)` = the shared attack action's frame move |
| any | `+0x54c` (float) counts down → on expiry `slot 0x7a8(this, this+0x540, (int)this[0xa9])`; if state **5** then `slot 0x460` (end) |
| any | `+0x560` (float) counts down → on expiry `slot 0x798(this)` |
| **2** | `+0x564` counts down → `FUN_141a3eaa0(this)` (place the next wall segment) |
| **6** | `+0x568` counts down → `state = 7`, then `FUN_141e37460(entity->+0x98, this+0x578, 0x10, slot 0x628(this), lambda PTR_LAB_1434e1bc0, 1, 3, 1)` — a 16-byte payload emitted as an effect |
| **7** | `+0x56c` counts down → `slot 0x7b8(this)` |

`+0x568` is the `stat 0x3d5f / 1000` value from the constructor: **the stat-derived number is the
state-6 dwell time**, and its expiry is what moves the wall to state 7 and emits the effect. This
is the one place in the Exarch's code where a data number has a nameable job.

**Placing the next segment** — `FUN_141a3eaa0` (368 B) `read-in-disassembler`:

```c
/* 141a3eb1e */  edi = 4;                       /* random low bound  */
/* 141a3eb30 */  r9d = 7;                       /* random high bound */
/* 141a3eb3e */  call 0x1404d0990(&out, ?, 4, 7);      /* random integer in [4,7] */
/* 141a3eb43 */  this->dword+0x558 = out;
/* 141a3eb49 */  cmp eax, esi (the PREVIOUS +0x558) ; je re-roll
/* 141a3eb50 */  edi -= eax;                    /* 4 - i */
/* 141a3eb55 */  seg = *(qword*)(*(qword*)(this+0x528) + i*8)     /* marker handle */
                  slot 0x7b0(this, *(int*)(seg->+0x98 + 0x294), (float)(4 - i) * 1.5707964);
                  this->dword+0x55c += 1;                          /* 141a3eb87 */
                  *(dword*)(this+0x560) = 0x3e800000;              /* 0x3e800000 == 0.25f */
                  if (this->dword+0x55c > *(uint*)(this+0x2d4)) { state = 3; return; }
                  state = 2;
                  *(float*)(this+0x564) = stat(0x3d5e) / 1000.0;   /* 141a3ebbe */
```

Verified constants:

| constant | value | site |
|---|---|---|
| marker slots required | **8** (and exactly) | `0x141a3e912` `cmp rax,0x40` |
| reserve for markers | **8** | `0x141a3e54f` `mov qword [rbp+0x68],8` |
| segment rotation step | **`1.5707964` rad = π/2 = 90°** | `(4 - i) * 1.5707964` |
| inter-segment delay | **`0.25` s** | `0x141a3eb8d..` `0x3e800000` |
| random segment index | **`[4, 7]`**, must differ from the previous | `0x141a3eb1e` / `0x141a3eb30` / `0x141a3eb49` |
| segment counter limit | `*(uint*)(this+0x2d4)` — a base-action field, `not-established` | `0x141a3eb9d` `cmp eax,[rbx+0x2d4]` |
| ms→s divisor | `1000.0f` at `0x1436af378` | `divss` |

So the wall is a **ring of eight markers, 90° apart**, walked in a random order that never repeats
consecutively, starting from indices 4–7, at 0.25 s plus a stat-driven pause per segment, and the
`+0x294` int of each marker entity is what the placement call is handed.

**Where the eight markers come from.** They are **not** positions in this action's packet. The
constructor collects them at build time from `FUN_1401aff80(entity, &out, 0x2034ce26)`, a
component query on the caster keyed by the in-function hash `0x2034ce26`, and averages two ints
(`+0x294`, `+0x298`) across them. `read-in-disassembler` for the query and the collection;
`inferred-from-caller` for what `0x2034ce26` denotes (a marker component on the boss entity).

**`Metadata/Projectiles/CleansingFireWall`** (`0x1434dfcd0`, 38 wide chars) is appended to the
action's object list by `FUN_141a3e810` (`read-in-disassembler`, `L"Metadata/Projectiles/CleansingFireWall"`
at `0x141a3e82e`, length `0x26` at `0x141a3e838`). So each wall segment is that projectile entity,
spawned by the data, not by this class.

### 4.2 `SummonMovingFlameWall` — `0x1412cfac0` — table value + per-frame path

`read-in-disassembler`, 488 B:

```c
if (!clone) { /* the standard 3-probe variant dispatch: FUN_1419e5860 / 5900 / 59B0 */ }
puVar3 = FUN_142c8cb50(0x370, ...);                /* 1412cfb7c: mov ecx,0x370 */
FUN_1419e9b10(puVar3, 0x22c3, this, def);          /* 1412cfba5 */
*(byte  *)(puVar3+0x318) = 0;                       /* 1412cfbaa */
*(dword *)(puVar3+0x31c) = 0;                       /* 1412cfbb1 */
*(qword *)(puVar3+0x324) = 0;                       /* 1412cfbb7: +0x324 and +0x328 */
container_init(puVar3+0x32c);                       /* 1412cfbc5 call 0x1400f0be0 */
*(qword *)(puVar3+0x000) = &PTR_FUN_1433e4e78;      /* 1412cfbd2 */
*(qword *)(puVar3+0x0a8) = &PTR_FUN_14323e408;
container_init(puVar3+0x354);                       /* 1412cfbea */
handle = FUN_141940aa0(this, this->byte+0x174);
(*vtbl)(handle, 0x15d);                             /* 1412cfc04: mov edx,0x15d */
FUN_140199c10(&key, ...);
row = FUN_14228bed0(&row, 0x8b4c2997, &key);        /* 1412cfc29: table hash 0x8b4c2997 */
i = *(int*)(row+0x24);                              /* 1412cfc42 */
*(float *)(puVar3+0x35c) = (float)i;                /* 1412cfc5a: cvtdq2ps, NO /1000 */
list_head(puVar3+0x360) = 0, +0x368 = 0;            /* 1412cfc6e */
sentinel = FUN_142c8cb50(0x30);  sentinel->+0x18 = 0x101;  *(list_head) = sentinel;  /* 1412cfc86 */
```

| field | source | scaling |
|---|---|---|
| `+0x35c` (float) | `(float)*(int*)(row+0x24)` of the row found by table hash `0x8b4c2997`, selected by stat key `0x15d` | **none** — a raw integer becomes the float, so this is a duration in whatever unit the row carries, not ms→s |
| `+0x360` | intrusive list head, sentinel of `0x30` bytes with `+0x18 = 0x101` | — |

`read-in-disassembler`; the `+0x24` member is the same "row +0x24" member the Eater's
`SingleGroundLaser` copies into `+0x344` as a cast time, so it is a per-row timing value
(`inferred-from-caller` for the semantics, the offset is read).

**FrameMove** — slot 36 = `0x141494020` (80 B):

```c
if (*(int*)(this+0x31c) == 3) {
  f = dt + *(float*)(this+0x350);  *(float*)(this+0x350) = f;
  pf = FUN_141c4f0f0(this, &out8, f);        /* evaluates the path at time f */
  *(qword*)(this+0x354) = *(qword*)pf;       /* 8 bytes = two floats */
  FUN_141494b30(this, 1);
}
```

So the moving wall is a **parametric curve evaluated per frame** into `+0x354`, only in variant 3.
The curve's shape is not in this class (`not-established`; it would need `0x141c4f0f0`).

### 4.3 `PushMovingFlameWall` — `0x141276eb0` — **nothing at all**

`read-in-disassembler`, 287 B, the entire body after the three variant probes:

```c
puVar2 = FUN_142c8cb50(0x318, ...);      /* 141276f7f */
FUN_1419e9b10(puVar2, -0x207b, this, def);   /* 0xdf85 */
*(qword*)(puVar2+0x000) = &PTR_FUN_14323e928;
*(qword*)(puVar2+0x0a8) = &PTR_FUN_14323e408;
return puVar2;
```

`0x14323e928` is **the base action table**. Diffing `0x14323e928` against itself is trivially
empty, and `SummonSpecificMonsters` writes the very same two pointers. **This is a stronger
negative than the Eater's `EmptyActionSpell`:** that class at least had its own base constructor
(`0x1419cf930`) and its own vtable (`0x1434bbfc8`). `PushMovingFlameWall` has neither — the
`ActionTypes` row exists, the constructor exists, and the object it builds is indistinguishable
from a tentacle-summon. Whatever "push the moving flame wall" does, it does it through the base
action's own machinery and through the skill's stats.

### 4.4 `MonsterMortar` — `0x141a13160` — the bug barrage

`read-in-disassembler`:

```c
FUN_1419f13b0(this, 0x8af4, def, ctx);      /* 141a13172, its own base */
*(this+0x000)=&PTR_FUN_1432a9f28; +0x0a8, +0x310, +0x318, +0x320 as for CleansingFireWall
key = { L"Data/MonsterMortar.dat", 0x16 };   /* 141a1318b: 22 wide chars at 0x1434d4390 */
table = FUN_1421d6540();
row   = FUN_141a1be10(table, &key, &key, ctx);         /* the mortar table lookup */
handle = FUN_141940aa0(this, this->byte+0x174);
sel   = (*vtbl)(handle, 0x1921);                       /* 141a131b5: mov edx,0x1921 */
FUN_142257c90(this+0x520, sel, &row);                  /* row handle into +0x520 */
*(qword*)(this+0x530)=0; *(qword*)(this+0x538)=0; *(word*)(this+0x540)=0;
if (*(char*)(*(qword*)(this+0x520) + 0x3a) == 0) *(byte*)(this+0x330) = 0;
```

The wide literal at `0x1434d4390` was read from the PE: `D\0a\0t\0a\0/\0M\0o\0n\0s\0t\0e\0r\0…`, i.e.
**`Data/MonsterMortar.dat`**, 22 characters, matching the length `0x16` pushed next to it. This is
`read-in-disassembler` for the literal and `read-in-build` for the table.

**Stat key `0x1921` is a `.dat` row selector.** `FUN_142257c90(this+0x520, sel, &row)` stores the
selected `MonsterMortar` row at `+0x520`, and the action then reads `row+0x3a`. The same key
`0x1921` appears in `GeometrySpell` and `GeometryAttack` (§4.5, §4.6) handing the same kind of
small integer to `FUN_141967050`, which builds the geometry sub-object from a row index.

**StartAction** — slot 31 = `0x141a13400`, `read-in-disassembler`:

* if `slot 0x310(this) == 5`: find the caster's target entity, read the 2-int coordinate pair from
  `[+0x130]`, take the delta against the actor's `+0x294`/`+0x53`, `atan2` it
  (`FUN_140e2daf0` / `FUN_140e2dd60(6.2831855)` — **2π normalisation**), and call
  `FUN_141e35920(entity, angle)` — the mortar **aims at the current target**;
* `code = FUN_141a136f0(this+0x520)` (the row's variant); if the code is **`0xb3`** the animation
  row becomes **`0x14`** (decimal 20 = the `Animation.dat` row `SpellProjectile`); the client's own
  diagnostic for the other branch is `MonsterMortar Variation not recognized` (`0x1434d4368`);
* `*(byte*)(this+0x2b8) = 0`.

So `0xb3` is the sentinel "unrecognised variant" and `0x14` its replacement animation row — the
one the project's AI doc already measured for the mortar family.

Two more `MonsterMortar` diagnostics exist and are worth knowing for a port
(`read-in-build`, `decomp.db` `string`):
`MonsterMortarAttack attempted to use mortar_projectile_distance_override with a self targetted cast.`
(`0x1434d4420`) and `MonsterMortar Variation not recognized` (`0x1434d4368`).

### 4.5 `GeometryAttack` — `0x1412d3e10` — the dash slash

`read-in-disassembler` (the only `ba bd d9 00 00` in the image):

```c
puVar4 = FUN_142c8cb50(0x4c8, ...);                  /* 1412d3e9b */
FUN_141b58460(puVar4, -0x2643, this, def);           /* its OWN base, not 0x1419e9b10 */
handle = FUN_141940aa0((longlong)puVar4, puVar4->byte+0x174);
sel    = (*vtbl)(handle, 0x1921);                     /* 1412d3f02: mov edx,0x1921 */
FUN_141967050(puVar4+0x338, sel, ...);                /* geometry sub-object at +0x338 */
*(qword*)(puVar4+0x000)=&PTR_FUN_143559970; *(qword*)(puVar4+0x338)=&PTR_FUN_14355a410;
FUN_141322270(&ctx, puVar4); FUN_1412cd730(&ctx);
FUN_1412cd7b0((longlong)(puVar4+0x350), lVar1);       /* a handle at +0x350 */
*(qword*)(puVar4+0x000)=&PTR_FUN_1433fc928; *(qword*)(puVar4+0x338)=&PTR_FUN_1433fb938;
```

| field | source |
|---|---|
| `+0x338` | geometry sub-object, selected by **stat key `0x1921`** as a `GeometryAttack.dat` row index |
| `+0x350` | handle from the action/target context (`FUN_141322270` → `FUN_1412cd7b0`) |

**FrameMove** — slot 35 = `0x141c51d00` (50 B), and it is two calls:

```c
FUN_1419685d0(param_1 + 0x67, dt);   /* +0x338: the geometry sub-object's own frame move */
FUN_141940700(param_1, dt);          /* the shared base */
```

So the dash slash's actual motion and hit window live in the `+0x338` object built from the
`GeometryAttack` row — **if the row index is absent, nothing moves**.

### 4.6 `GeometrySpell` — `0x141514b10` — the lantern explosion

`read-in-disassembler`:

```c
FUN_1419e9b10(this, -0x330a, def, ctx);              /* -0x330a & 0xffff == 0xccf6 */
handle = FUN_141940aa0(this, this->byte+0x174);
sel    = (*vtbl)(handle, 0x1921);                      /* 141514b56: mov edx,0x1921 */
FUN_141967050(this+0x318, sel, ...);                  /* geometry sub-object at +0x318 */
*(this+0x000)=&PTR_FUN_14353bc00; *(this+0x0a8)=&PTR_FUN_14323e408;
*(this+0x318)=&PTR_FUN_14353ac30;
FUN_141322270(&ctx, this); FUN_1412cd730(&ctx);
FUN_1412cd7b0((longlong)(this+0x330), lVar1);          /* a handle at +0x330 */
*(this+0x000)=&PTR_FUN_143444e98; *(this+0x318)=&PTR_FUN_143446c70;
```

Same `0x1921` row selector → `+0x318`. Slot 4 (`0x141bcb2e0`) reads `+0x338` and `+0x318`.

### 4.7 `EmptyActionSpell` — `0x1419bf0b0` (4.6 KB of nothing)

`0x348` bytes, base `0x1419cf930(0x48a2)`, two vtable writes. Both `EASCleansingBossBugBarrage`
(cast 4000 ms) and `EASCleansingBossMurderLantern` (cast 6000 ms) land here. Everything those two
skills do is animation plus stats.

### 4.8 `DashToTarget` — `0x141b95200` — one stat, no division

```c
FUN_1419e9b10(this, 0x26fa, def, ctx);
*(this+0x000)=&PTR_FUN_1433840f8; +0x0a8; *(this+0x318)=&guard_check_icall_1432436e0;
i = (*vtbl)(FUN_141940aa0(this, this->byte+0x174), 0x19e2);   /* 141b95210 */
*(float*)(this+0x320) = (float)i;      /* NO /1000 */
*(dword*)(this+0x324)=0; *(word*)(this+0x328)=0; *(byte*)(this+0x32a)=0; *(qword*)(this+0x330)=0;
```

`0x19e2` with **no** `/1000` — a distance or a speed, not a duration. The absence of the divisor is
the discriminator, exactly as for the Eater's dash.

### 4.9 `SummonSpecificMonsters` — `0x1419b6870` (pure shell)

`0x318` bytes, base `0x1419e9b10(-0x3ac7)`, two vtable writes, nothing else. `SSMUberExarchMinotaur`
is entirely a data-driven summon.

### 4.10 `Melee` — `0x141acc820` (and two more ctors)

```c
FUN_141b71600(this, -0x4e78, def, ctx);   /* -0x4e78 & 0xffff == 0xb188 */
*(this+0x000)=&PTR_FUN_14327d668; +0x0a8; +0x310; +0x318; +0x320;
return this;
```

Five vtable pointers and a base call; **not one field**. The base `0x141b71600` is already named in
the address index as *"Melee ctor: `attack_repeat_count` (stat 0x4eb) becomes action `+0x2d0`"*, so
the melee reach and repeat count arrive through the stat set, not through this class.

`MeleeAtAnimationSpeedFireUnique` is the Exarch's only melee effect and it resolves here.

---

## 5. Hit timing: animation events, confirmed again

The client's own type descriptors name the per-class methods. They are **TypeDescriptors of
lambdas captured inside those methods**, so they carry the full `Class::Method` name and **no VA**
(the project already proved `.text` has zero references to such descriptors). `read-in-build`,
`decomp.db` `string`:

| descriptor VA | name | what it establishes |
|---|---|---|
| `0x1444f74f0` | `.?AV<lambda_1>@?4??Deserialise@GeometryAttackBase@Actions@@MEAAXAEAVBufferStreamIn@Utility@@@Z@` | **`Actions::GeometryAttackBase::Deserialise(Utility::BufferStreamIn&)`** exists — the dash slash's shape is streamed in |
| `0x1444f7090` | `.?AV<lambda_1>@?9??Execute@GeometryAttackBase@Actions@@IEAAXAEBUStandardEvent@Animation@@@Z@` | **`Actions::GeometryAttackBase::Execute(Animation::StandardEvent const&)`** |
| `0x1444f7560` | `.?AV<lambda_1>@?4??GenerateHitCallback@GeometryAttackBase@…` | hit callback generator |
| `0x1444f76b0` | `.?AV<lambda_1>@?7??GenerateGEALCallback@GeometryAttackBase@…` | GEAL (scripted) callback |
| `0x1444f6a90` | `.?AV<lambda_1>@?1??GenerateCallback@GeometryAttackBase@…?$function@$$A6AXAEAVGameObje…` | `std::function<void(GameObject&, …)>` callback generator |
| `0x1444f9800` | `.?AV<lambda_1>@?BG@??FrameMove@SingleGroundLaser@Actions@@MEAAXM@Z@` | **`Actions::SingleGroundLaser::FrameMove(float)`** (not an Exarch class, but the measured model) |
| `0x1444f8540` | `.?AV<lambda_1>@?8??SpawnNewObject@SpawnObject@Actions@@IEAAXAEBUStandardEvent@Animation@@@Z@` | **`Actions::SpawnObject::SpawnNewObject(Animation::StandardEvent const&)`** |
| `0x1444d8a00` | `.?AV<lambda_1>@?1??ActionComplete@CleansingFireWallClient@Actions@@MEAAXXZ@` | **`Actions::CleansingFireWallClient::ActionComplete()`** |
| `0x1444d8a60` | `.?AV<lambda_1>@?1??StartCleansingFireWall@CleansingFireWallClient@Actions@@MEAAXXZ@` | **`Actions::CleansingFireWallClient::StartCleansingFireWall()`** |
| `0x1444f84e0` | `.?AV<lambda_1>@?BI@??FrameMove@CleansingFireWall@Actions@@MEAAXM@Z@` | **`Actions::CleansingFireWall::FrameMove(float)`** |

**The parameter type is the answer.** `Animation::StandardEvent const&` on `Execute` and
`SpawnNewObject` means the Exarch's dash-slash hit and his object spawns fire on **named animation
events**, not on a per-frame tick — the same conclusion `monster-ai-and-combat.md` reached for
ordinary monsters. What *is* per-frame is `FrameMove(float)`, and it only advances timers and
evaluates the moving-wall path; it never applies a hit in any body read here.

The `FrameMove(float)` implementations were located through the class vtables (they are all in
**slot 35**, with `SummonMovingFlameWall` the one exception at **slot 36**):

| class | `FrameMove(float)` VA | size | what it does |
|---|---|---|---|
| `CleansingFireWall` | **`0x141a3f060`** | 471 B | the six-state machine of §4.1 |
| `GeometryAttack` | **`0x141c51d00`** | 50 B | `FUN_1419685d0(this+0x338, dt)` then the base |
| `SummonMovingFlameWall` | **`0x141494020`** (slot 36) | 80 B | the path evaluation of §4.2 |
| (shared attack base) | `0x141babb20` | — | called by `CleansingFireWall`'s FrameMove |

`Actions::CleansingFireWallClient::*` proves the class also has a **client-side** half; the
`CleansingFireWall` object at `0x1434e0c60` is what `StartCleansingFireWall` drives
(`inferred-from-caller`: the descriptor names both, the call site between them was not read).

---

## 6. The wire: `SummonMovingFlameWall` packet, and why the client cannot tell you the geometry

Only one Exarch class has a packet layout simple enough to read end to end, and it is a matched
serialiser/deserialiser pair on its vtable. **`read-in-disassembler` throughout.**

| role | slot | VA | size |
|---|---|---|---|
| **serialise** | 86 | `0x141c4f250` | 533 B |
| **deserialise** | 87 | `0x141c4f470` | 802 B |

Both begin with the same gate:

```c
if (*(char*)(this + 0x11e) == '\0') {           /* not the local authority */
    entity = FUN_14013e1b0(...) -> FUN_14013e220(entity->+0x260);
    FUN_141dc0bc0(entity, stream);              /* delegate to the entity's own action stream */
    return;
}
```

so the layout below applies **when the action owns the bytes** (`+0x11e != 0`).

### Deserialiser field order (`0x141c4f470`)

| # | width | destination | how | notes |
|---|---|---|---|---|
| 0 | — | `*(byte*)(this+0x318) = 1` | not wire | marks "active" |
| 1 | **1 byte** | `uint` at **`+0x31c`** | bounds-checked | **variant / mode**; every later branch keys off it |
| 2 | **8 bytes** | **`+0x324`** and **`+0x328`** | `FUN_140df7350(stream, &this+0x324)` | that helper reads *two* u32 back to back (read and confirmed at `0x140df7350`) |
| 3 | **4 bytes** | `+0x334` | | |
| 4 | **4 bytes** | `+0x338` | | |
| 5 | **4 bytes** | `+0x33c` | | |
| 6 | **4 bytes** | `+0x34c` | | |
| 7 | if `+0x31c == 1` | **4 bytes** | `+0x320` | |  |
| 8 | if `+0x31c == 3` | **4 bytes** | `+0x320` | | |
| 9 | if `+0x31c == 3` | **8 bytes** | `+0x32c`, `+0x330` | `FUN_140df7350` again | |
| 10 | if `+0x31c == 3` | **1 byte** | `+0x348` | | (tail truncated in the read) |

**Fixed prefix = 1 + 8 + 4 + 4 + 4 + 4 = 25 bytes**; variant 1 adds 4 (29 total); variant 3 adds
13 so far (38 total) plus the unread tail.

The serialiser writes the identical sequence in the identical order — byte `+0x31c`; u32 `+0x324`;
u32 `+0x328`; u32 `+0x334`; u32 `+0x338`; u32 `+0x33c`; u32 `+0x34c`; then the variant branches. The
two sides agree field for field, which is what makes this layout trustworthy.

Note the two **u32 written separately but read as one 8-byte helper**: a port that mirrors only
one of them would land every following field 4 bytes early.

### Why this is the headline

* `CleansingFireWall`'s eight markers are **entities found on the caster** (`0x2034ce26` query),
  not coordinates in this action's bytes — the class has no `Deserialise` that carries positions.
* `GeometryAttack`'s shape comes in through `GeometryAttackBase::Deserialise(BufferStreamIn&)`
  (§5), whose body was **not** located: the descriptor gives the name and no VA, and the vtable
  slot that would carry it could not be singled out (see §8).
* `GeometrySpell`, `SummonSpecificMonsters`, `EmptyActionSpell` and `DashToTarget` inherit the
  shared action stream and add nothing.

⇒ **The client cannot tell you the Exarch's attack geometry.** The numbers a report wants — beam
width, explosion radius, the wall's ring radius, the dash distance — are either in a `.dat` row
selected by `stat 0x1921`, in the granted-effect stat set (`0x3d5e`, `0x3d5f`, `0x19e2`, `0x168`,
`0xcb2`, `0x7b1`), or in a server frame. None of them is a literal in any body read here. The one
number the client does own is the **eight-marker ring with 90° spacing**.

---

## 7. AI and the state machine: it is server-side, and here is the evidence

**Verdict: the Exarch's cast choice, ordering and cooldowns are not in the client. The client is a
dumb player of whatever action it is handed.** That is the same conclusion
`monster-ai-and-combat.md` §5 and `monster-skills.md` reached for ordinary monsters, and the
Exarch adds four independent pieces of evidence:

1. **`Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss.ais` is never named.**
   `strings ".ais"` → **0 strings** in the whole image; `strings "CleansingBoss.ais"` → **0**.
   No file loader in the client asks for an `.ais`.
2. **The `.ais` schema string is dead data.** `task_name, cooldown, if_actions, else_actions`
   (`0x1435dd318`, ASCII) is the AIS column header, and `decomp.db` records **0 functions**
   referencing it. The format is known to the build and unreferenced by it.
3. **`ActiveSkills.AIFile` is empty for all sixteen of the Exarch's rows** (§1, `read-in-build`),
   so even the data does not point this fight at an AI file.
4. **There is no skill-chooser vocabulary.** `strings "SkillSelection"` → 0,
   `strings "MonsterSkill"` → 0, `strings "BehaviourSelector"` → 0. `ForceSkillIntoCooldown`
   (`0x1435b6f08`) and `Data/MiscCooldowns.dat` (`0x1435f8a48`) exist but belong to the player/UI
   side; nothing in the monster action family reads them.

**What the client *does* own is a per-action mini state machine**, and it is worth naming so a
server port can drive it:

| class | state field | states seen | transitions |
|---|---|---|---|
| `CleansingFireWall` | `(int)*(this+0x520)` | **2, 3, 4, 5, 6, 7** | `2 → 2` while `+0x55c <= *(uint*)(+0x2d4)`, else `2 → 3`; state 4 → 5 on `slot 0x460` when `+0x54c <= 0`; state 6 → 7 when `+0x568` expires, then emits the `FUN_141e37460` effect; state 5 and 7 end through `slot 0x460` / `0x7b8` |
| `SummonMovingFlameWall` | `(int)*(this+0x31c)` (wire variant) | **3** | variant 3 runs the path evaluator each frame |
| everything else | — | — | no state field written |

`read-in-disassembler`, `0x141a3f060` (`CleansingFireWall::FrameMove`) and `0x141a3eef0`
(state-2 and state-4 handlers).

So the sequencing *inside one flame-wall cast* is client-side and hardcoded (eight segments,
random order, 0.25 s + stat pause, 90° apart). The sequencing *between the boss's sixteen skills*
— which effect, in what order, when — is entirely the server's, and the client will play any of
them as soon as it is told to.

**`re.db` has no AIS reader.** `select … from client_data_reader where file like '%ais%'` returns
**0 rows**; the `client_data_reader` table (897 rows / 332 files) has no AI-file entry at all,
which is the schema-level form of the same negative.

---

## 8. Not established, and what would settle it

| # | gap | evidence that would settle it |
|---|---|---|
| 1 | **`GeometryAttackBase::Deserialise`'s body and its wire order.** The descriptor names it, gives no VA; the `GeometryAttack` vtable has four candidate `(this, stream)`-shaped slots (`0x141c52060` 394 B, `0x141c51aa0` 376 B, `0x141c51dd0` 331 B, `0x141c52000` 87 B) and none was proven to be it. | read `0x141c52060` / `0x141c51aa0` / `0x141c51dd0` and look for the bounds-checked-cursor idiom `*(T*)(base + pos); pos += n` plus the `FUN_142ce6a40` abort, as was done for `MavenRotatingBeams` at `0x141bc2610`. |
| 2 | **`stat 0x1921`'s meaning.** It is used as a `.dat` row index in three classes (§4.4–4.6); the project's index also shows it cached as a plain int at `+0x334` in `0x141af41c0`. It is **not** a `Stats._row` (6433 is `trigger_skill_restriction`). | find the vtable implementation of the handle returned by `0x141940aa0` and read which array `(*vtbl)(handle, key)` indexes; or dump the value live beside the effect's stat set. |
| 3 | **Stats `0x3d5e`, `0x3d5f`, `0x19e2`, `0x15d`, `0x168`, `0xcb2`, `0x7b1`.** The scaling is proven, the semantic names are not. | the same route as #2; or one live cast with the object's fields dumped beside the granted-effect stat-set row. |
| 4 | **What `*(uint*)(this+0x2d4)` bounds.** It is the `CleansingFireWall` segment-counter ceiling (§4.1) and sits next to `+0x2d0`, which the index names as `attack_repeat_count` from `stat 0x4eb`. Whether `+0x2d4` is a second count or the same count's high half was not read. | read `0x141b71600` (the named Melee ctor, 361 B) and see whether it writes both `+0x2d0` and `+0x2d4`. |
| 5 | **The moving-wall path (`FUN_141c4f0f0`).** It returns 8 bytes (two floats) written to `+0x354`, presumably a position along the wall. | read `0x141c4f0f0`. |
| 6 | **What `0x2034ce26` denotes.** The component query that produces the eight markers; the hash is an in-function immediate, so no `dataref` row exists for it and it could not be named from the string table. | find the component registry entry for `0x2034ce26`, or a second function using the same immediate. |
| 7 | **The tail of the variant-3 deserialise branch** (`0x141c4f470` past the `+0x348` byte read). | read `0x141c4f470` from `0x141c4f6..` to its end (`802 B`). |
| 8 | **`CleansingFireWallClient`'s relation to `CleansingFireWall`.** Both are named by descriptors; the call path between `StartCleansingFireWall` and the action object was not read. | find the caller of the function that owns descriptor `0x1444d8a60`. |

---

## 9. Coverage

Read: all ten constructors and the factory/allocator for each; `CleansingFireWall`'s slot 31,
slot 35 and `FUN_141a3eaa0` / `0x141a3e810` / `0x141a3eef0`; `SummonMovingFlameWall`'s slots 36,
86, 87; `GeometryAttack`'s slot 35; `MonsterMortar`'s slot 31; the full vtable of every class
against the base `0x14323e928` for 163 slots; `data/client.db` `GrantedEffects` / `ActiveSkills` /
`ActionTypes` for the sixteen effects; `data/re.db` `resource_link` / `address_map` /
`client_data_reader`; `data/decomp.db` `function` / `string` / `string_ref`.

**Not read**: the bodies of `GeometrySpell`'s and `GeometryAttack`'s remaining overridden slots;
`CleansingFireWall`'s slots 24, 25, 38, 40, 41, 53, 55, 79, 106, 117, 151; `Melee`'s other two
constructors' bodies; the `Data/MonsterMortar.dat` / `GeometryAttack.dat` / `GeometrySpell.dat` row
contents (that is the skill/data agent's territory). Nothing above is claimed for those.
