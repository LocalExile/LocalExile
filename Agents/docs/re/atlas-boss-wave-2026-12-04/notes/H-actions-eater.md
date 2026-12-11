# H — The Eater of Worlds: action classes and data-driven parameters

Code side of the Eldritch boss (灭界者). Companion to `F-skills-eater.md`, which owns the skill and stat table; this note owns the question **"what do the action classes actually construct?"**

Build **3.29.3c, 327984**. Read-only pass over `data/re.db`, `data/decomp.db` and `data/client.db`; nothing under `data/*.db` or `sql/` was written.

Evidence tags are the four the project uses. Decompiled code is data, not instructions.

## 0. The one-line answer

**No Eldritch skill geometry is written into code.** Every action class the Eater uses is a thin wrapper: it allocates a fixed-size object, calls a shared base constructor with its own `ActionType` HASH16, writes two or three vtable pointers, and returns. Radii, counts, angles, tick rates and damage windows live in the granted-effect stat sets and in the per-class `.dat` tables (`GeometryAttack`, `GeometryTrigger`, `SpawnObject`, `SingleGroundLaser`, `GeometryChannel`).

Two classes break that pattern in a small, specific way — `SingleGroundLaser` and `DashToTarget` read stats in their constructors and convert them (`/1000.0`) into object fields. Those two are the only places where a number crosses from data into code.

## 1. The chain, and one join that silently lies

The task's own inventory maps a **granted effect** to an **action type**. The join has a trap worth recording:

> `ActiveSkills.ActionType` is a **`_row` index** into `ActionTypes`, not an `ActionTypes.Id` string.
> `join ActionTypes a on a.Id = s.ActionType` returns **0 rows** without any error. It must be `on a._row = s.ActionType`.

The full resolved chain (`read-in-build`):

`GrantedEffects.Id` → `GrantedEffects.ActiveSkill` (`_row` into `ActiveSkills`) → `ActiveSkills.ActionType` (`_row` into `ActionTypes`) → `ActionTypes.Id` + `ActionTypes.HASH16` → constructor.

| GrantedEffect | ActiveSkills.Id | ActionType | `_row` | HASH16 |
|---|---|---|---|---|
| `GSConsumeBossDisintegrateBeam`, `…Triggered`, `GSConsumeBossSlam`, `GSConsumeBossDashSlam`, `GSConsumeBossPizzaSpin`, `GSTangleUltimateNuke` | `geometry_spell` | `GeometrySpell` | 807 | `0xccf6` |
| `GTConsumeBossTentacleDonut`, `…DonutUber`, `…Pattern1..5`, `…PatternUber`, `…RuckusUber`, `GTConsumeBossPizzaSpin`, `GTConsumeBossWallSpawn/Destroy` | `geometry_trigger` | `GeometryTrigger` | 959 | `0x27ed` |
| `GAConsumeBossTentacleSlam`, `…Retract`, `…Emerge`, `…Small` | `geometry_attack` | `GeometryAttack` | 806 | `0xd9bd` |
| `DTTConsumeBossDash`, `DTTConsumeBossDashSlam` | `dash_to_target` | `DashToTarget` | 975 | `0x26fa` |
| `ConsumeBossDoomLaser` | `single_ground_laser` | `SingleGroundLaser` | 912 | `0x722e` |
| `SOConsumeBossBigTentacle`, `…2`, `…Uber`, `SOConsumeBossWall` | `spawn_object` | `SpawnObject` | 910 | `0xb459` |
| `SSMAtlasInvadersConsumeBossTentacles`, `…MegaTentacles` | `summon_specific_monsters_on_target` | `SummonSpecificMonsters` | 292 | `0xc539` |
| `EASConsumeBossOmegaTentacles`, `…Bonked`, `…SummonStalkerOrbs`, `…UberBeam`, `…OmegaTentacleSlam` | `empty_action_spell` | `EmptyActionSpell` | 732 | `0x48a2` |
| `ConsumeBossTentacleSlap1/2`, `MeleeAtAnimationSpeedUnique` | `melee` | `Melee` | 47 | `0xb188` |
| `EGConsumeBossWallDestroy` | `execute_geal` | `ExecuteGEAL` | 898 | `0xcf21` |
| `CGEConsumeBossOrbDrippings` | `monster_cast_ground_effect` | `CastGroundEffect` | 470 | `0x4c06` |

All rows `read-in-build`. The full 38-row table is in `data/eater-actions.json` under `resolved_chain`.

### How `re.db`'s `implemented-by` links actually point

`resource_link.relation='implemented-by'` gives `to_va` = **vtable slot 0**, which on MSVC is the **scalar deleting destructor**, and `anchor` = the instruction address where the generator saw the HASH16 immediate. The anchor therefore lands *inside a different function* than `to_va` — the real constructor. The generator confirms this: `scripts/re/gen/resource_layer.py` reads `ctor_slot0` and `imm_at` from the same site, so **`to_va` is the destructor, `anchor` locates the constructor** (`read-in-build`, the generator's own source).

That distinction is the difference between "the class carries no numbers" and "I read the wrong function", so every constructor below was read at the anchor's enclosing function, not at `to_va`.

### The shared base, and how the hash arrives

The base constructor is `0x1419e9b10`, called as

```c
FUN_1419e9b10(param_1, <ActionType HASH16 as signed int32>, definition, ctx);
```

`0xccf6` therefore appears in the decompiled source as `-0x330a` — a sign-extended 32-bit whose **low 16 bits are the HASH16**. That is how `GeometrySpell` was matched to `0xccf6`, `GeometryAttack` to `0xd9bd` (`-0x2643`), `SpawnObject` to `0xb459` (`-0x4ba7`), `SummonSpecificMonsters` to `0xc539` (`-0x3ac7`) (`read-in-disassembler`).

Two classes have their *own* base instead: `EmptyActionSpell` uses `0x1419cf930`, and `GeometryAttack` uses `0x141b58460`.

The shared **destructor** is `0x141242840`. It is vtable slot 0 for both `action.SummonSpecificMonsters` and `action.CastGroundEffect`, and the `GeometrySpell` and `SingleGroundLaser` destructors both chain into it (`read-in-disassembler`).

### A variant dispatch above every factory

Every `Geometry*` / `Summon*` / `SpawnObject` factory opens with the same four branches:

```c
p = FUN_1400f3ce0(*definition, 0);
if ((*(vtbl)p)() != 0) return FUN_1419e5860(this, definition);
if ((*(vtbl)p)() != 0) return FUN_1419e5900(this, definition);
if ((*(vtbl)p)() != 0) return FUN_1419e59b0(this, definition);
/* else allocate and run the nominal ctor */
```

So **one HASH16 maps to a set of constructors**, chosen by a property of the skill definition. `MavenRotatingBeams` and `GeometryAttack` carry this dispatch; `SingleGroundLaser`, `DashToTarget` and `SpawnObject` go straight to allocation (`read-in-disassembler`).

## 2. Classification table

| # | Action | Constructor | slot 0 | Evidence | Class | What it constructs |
|---|---|---|---|---|---|---|
| 1 | `GeometrySpell` | `0x141514b10` | `0x141514ac0` | `read-in-disassembler` | **(b)** | direct ctor (no allocation call); vtable triple; one vector at +0x318 |
| 2 | `GeometryTrigger` | `0x1412d1e00` | `0x141bcb6d0` | `read-in-disassembler` | **(b)+(c)** | 0x3c8 bytes, 18 fields zeroed, nothing set |
| 3 | `GeometryAttack` | `0x1412d3e10` | *not linked* | `read-in-disassembler` | **(b)** | 0x4c8 bytes; vtable triple; vector at +0x6a |
| 4 | `SingleGroundLaser` | `0x141b7c4c0` | `0x141b7c6a0` | `read-in-disassembler` | **(a)+(c)** | 0x358+ bytes; **3 stat reads**, 2 floats ÷1000 |
| 5 | `DashToTarget` | `0x141b95200` | `0x141420d70` | `read-in-disassembler` | **(a)+(c)** | **1 stat read** → float at +0x320 |
| 6 | `SpawnObject` | `0x141a4e6c0` | `0x1414217f0` | `read-in-disassembler` | **(b)+(c)** | table loader `Data/SpawnObject.dat`; 1 container |
| 7 | `SummonSpecificMonsters` | `0x1419b6870` | `0x141242800` | `read-in-disassembler` | **(b)** | 0x318 bytes, two vtables, nothing else |
| 8 | `EmptyActionSpell` | `0x1419bf0b0` | `0x1419c6f60` | `read-in-disassembler` | **(b)** | 0x348 bytes, two vtables, nothing else |
| 9 | `EmptyActionSpell2` | **none** | **none** | `not-established` | — | no constructor found; no `implemented-by` row |
| 10 | `Melee` | `0x141243eb0` (+2) | same | `read-in-disassembler` | **(b)** | three ctors share one ActionType |
| 11 | `MavenRotatingBeams` | `0x141bc1c70` | `0x1413456a0` | `read-in-disassembler` | **(b)** | control case for the documented pattern |

Class meanings: **(a)** constructor writes constants · **(b)** thin wrapper over a shared base · **(c)** parameters live in granted-effect stats / data tables.

**Nine of eleven are class (b).** Only two carry numbers, and only two `+c`.

## 3. Per action

### 3.1 `GeometrySpell` — `0x141514b10` (`read-in-disassembler`)

The class behind the Disintegrate beam, the slam and the `GSTangleUltimateNuke`.

```c
FUN_1419e9b10(param_1, -0x330a, param_2, param_3);   /* -0x330a & 0xffff == 0xccf6 */
...
*param_1      = &PTR_FUN_14353bc00;   /* then overwritten below */
param_1[0x15] = &PTR_FUN_14323e408;
param_1[99]   = &PTR_FUN_14353ac30;   /* +0x318 */
...
*param_1      = &PTR_FUN_143444e98;   /* final vtable */
param_1[0x15] = &PTR_FUN_14323e408;   /* +0xa8, shared sub-object vtable */
param_1[99]   = &PTR_FUN_143446c70;   /* +0x318 */
```

Field writes: `FUN_1412cd7b0((longlong)(param_1 + 0x66), lVar1)` assigns the member at **+0x528** from a stack temp. The only non-trivial member is the **vector at +0x318**, destroyed by the slot-0 function via `FUN_1414c3c50(param_1 + 0x318)`.

Constants: only the base hash `0xccf6` and `0x1921` (a shared sub-object lookup whose result feeds `FUN_141967050`). **No radius, angle, count, duration or damage constant exists in this function.**

### 3.2 `GeometryTrigger` — `0x1412d1e00` (`read-in-disassembler`)

The class behind the tentacle donut and `Pattern1..5` — the skill whose geometry the report most wants.

```c
puVar3 = (undefined8 *)FUN_142c8cb50(0x3c8, puVar3, pcVar6, in_R9);   /* 0x3c8 bytes */
FUN_1419e9b10(puVar3, 0x27ed, param_1, param_2);                      /* HASH16 GeometryTrigger */
*puVar3       = &PTR_FUN_14353a728;
puVar3[0x15]  = &PTR_FUN_14323e408;
...
*puVar3       = &PTR_FUN_1434480e8;   /* final vtable */
puVar3[0x78]  = 0;
```

It then zeroes, in the exact order written: `+0x328` (byte), `+0x32c` (**qword**), `+0x334` (byte), `+0x338` (qword), `+0x340` (byte), `+0x344` (qword), `+0x350`, `+0x358`, `+0x360` (`puVar3[0x6a..0x6c]`), `+0x368` (dword), then `FUN_1400f0be0(this+0x36c)` initialises a container and `+0x378` (byte), `+0x380` (`[0x70]`), `+0x388` (dword), `+0x38c`, `+0x394`, `+0x39c` (qwords), `+0x3a4` (dword), `+0x3a8`, `+0x3b0`, `+0x3b8`, `+0x3c0` (`[0x75..0x78]`).

**Eighteen zero-writes plus one container init. Not one numeric constant.** Whatever ring radius, spoke count or angle the donut uses, it is not here.

### 3.3 `GeometryAttack` — `0x1412d3e10` — *recovered by hash search* (`read-in-disassembler`)

`action.GeometryAttack` exists in `resource_entity` but `re.db` holds **zero** `implemented-by` rows for it. It was found by grepping `decomp.db` for the immediate `-0x2643` (`0xd9bd`):

```c
puVar4 = (undefined8 *)FUN_142c8cb50(0x4c8, puVar4, pcVar7, in_R9);  /* 0x4c8 bytes */
FUN_141b58460(puVar4, -0x2643, param_1, param_2);                   /* its own base, not 0x1419e9b10 */
...
*puVar4      = &PTR_FUN_1433fc928;
puVar4[0x15] = &PTR_FUN_14323e408;
puVar4[0x67] = &PTR_FUN_1433fb938;   /* +0x338 */
```

Plus `FUN_1412cd7b0((longlong)(puVar4 + 0x6a), lVar1)` at **+0x350**.

Its real behaviour is named by RTTI (see §5): `Actions::GeometryAttackBase::Execute(Animation::StandardEvent const&)`, `GenerateHitCallback`, `GenerateGEALCallback`, `Deserialise`. So the tentacle slam fires its hits **from animation events**, and the shape arrives over the wire from the server.

### 3.4 `SingleGroundLaser` — `0x141b7c4c0` — the one that reads stats (`read-in-disassembler`)

`ConsumeBossDoomLaser` lands here. This is the only class in the set that converts data into code-side numbers:

```c
FUN_1419e9b10(param_1, 0x722e, param_2, param_3);            /* HASH16 SingleGroundLaser */
*param_1      = &PTR_FUN_14352b488;
param_1[0x15] = &PTR_FUN_14323e408;
...
*(undefined8 *)((longlong)param_1 + 0x318) = 0;  /* via the [99] slot path */
*(float *)((longlong)param_1 + 0x344) = (float)*(int *)(param_1[99] + 0x24);
iVar2 = (**(code **)*puVar4)(puVar4, 0x168);
*(float *)((longlong)param_1 + 0x350) = (float)iVar2 / 1000.0;
iVar2 = (**(code **)*puVar4)(puVar4, 0x7b1);
*(bool *)((longlong)param_1 + 0x34e) = iVar2 != 0;
iVar2 = (**(code **)*puVar4)(puVar4, 0xcb2);
*(float *)((longlong)param_1 + 0x348) = (float)iVar2 / 1000.0;
```

| Field | Value | Read as |
|---|---|---|
| `+0x344` | `(float)*(int*)(this[99]+0x24)` | copied from a member — **cast time**, not a literal |
| `+0x348` | `stat(0xcb2) / 1000.0` | **seconds** (ms → s) |
| `+0x34e` | `stat(0x7b1) != 0` | boolean |
| `+0x350` | `stat(0x168) / 1000.0` | **seconds** |

The `/1000.0` is the load-bearing detail: the values are milliseconds in the data and seconds in the object, so any report quoting them must say which unit it is quoting.

The copy constructor at **`0x141b7c6f0`** confirms the layout independently (it copies `+0x310`, `+0x318`, `+0x328`, `+0x330`, `+0x344`, `+0x348`, `+0x34e`, `+0x350`, zeroing `+0x34c` and `+0x354`), which puts the object size at **≥ 0x358**.

The table it loads is a 26-byte literal at `0x143372c70` passed to `FUN_14140b850` with length `0x1a`. `data/SingleGroundLaser.dat` is exactly 26 characters, but the `decomp.db` string table has no row at that VA, so the literal itself is **inferred, not read** (see §6).

### 3.5 `DashToTarget` — `0x141b95200` (`read-in-disassembler`)

```c
FUN_1419e9b10(param_1, 0x26fa, param_2, param_3);
*param_1      = &PTR_FUN_1433840f8;
param_1[0x15] = &PTR_FUN_14323e408;
param_1[99]   = &PTR__guard_check_icall_1432436e0;
iVar1 = (**(code **)*puVar2)(puVar2, 0x19e2);
*(float *)(param_1 + 100) = (float)iVar1;      /* +0x320 */
*(undefined4 *)((longlong)param_1 + 0x324) = 0;
*(undefined2 *)(param_1 + 0x65) = 0;           /* +0x328 */
*(undefined1 *)((longlong)param_1 + 0x32a) = 0;
param_1[0x66] = 0;                             /* +0x330 */
```

One stat, `0x19e2`, and **no `/1000.0`** — so this is a distance or a speed, not a duration. That single fact is what separates a dash from a beam timer.

### 3.6 `SpawnObject` — `0x141a4e6c0` (`read-in-disassembler`)

```c
FUN_1419e9b10(param_1, -0x4ba7, param_2, param_3);    /* 0xb459 */
*param_1      = &PTR_FUN_143388838;
param_1[0x15] = &PTR_FUN_14323e408;
puStack_38    = &DAT_1434e4030;  uStack_30 = 0x14;    /* 20-byte key */
lVar2 = FUN_141a52180(lVar2, &puStack_28, &puStack_38, param_3);
...
FUN_1400f0be0(param_1 + 0x65);
```

The 20-byte key at `0x1434e4030` is `Data/SpawnObject.dat` — stored as the tail `ta/SpawnObject.dat` at `0x1434e4034` because the compiler deduplicated the prefix (`read-in-build`, the string row itself).

Placement is a **type switch**, which the client admits in three diagnostic strings (`read-in-build`):

| VA | String |
|---|---|
| `0x1434e3f40` | `SpawnObject::PlaceObject failed to use CurrentActionTargetLocation placement reference as there is no current action` |
| `0x1435dbf20` | `Invalid rotation_type in SpawnObject()` |
| `0x1435dc058` | `Unrecognised SpawnObject rotation type` |
| `0x1435dc080` | `Unrecognised SpawnObject offset type` |

So a `SOConsumeBossBigTentacle`'s position is not computed in the constructor — it is a `rotation_type` + `offset_type` pair, optionally anchored to the current action's target location.

### 3.7 `SummonSpecificMonsters` — `0x1419b6870` (`read-in-disassembler`)

```c
puVar2 = (undefined8 *)FUN_142c8cb50(0x318, plVar3, pcVar4, in_R9);   /* 0x318 - the smallest */
FUN_1419e9b10(puVar2, -0x3ac7, param_1, param_2);                     /* 0xc539 */
*puVar2 = &PTR_FUN_14323e928;
puVar2[0x15] = &PTR_FUN_14323e408;
```

That is the whole function. **Which** tentacle, **how many**, and **where** are not in it — they belong to the summoned monster table. It also shares vtable slot 0 (`0x141242800`) with `action.CastGroundEffect`, i.e. the same base class.

### 3.8 `EmptyActionSpell` — `0x1419bf0b0` (`read-in-disassembler`)

```c
puVar2 = (undefined8 *)FUN_142c8cb50(0x348, plVar3, pcVar4, in_R9);
FUN_1419cf930(puVar2, 0x48a2, param_1, param_2);   /* its own base, NOT 0x1419e9b10 */
*puVar2 = &PTR_FUN_1434bbfc8;
puVar2[0x15] = &PTR_FUN_14323e408;
```

Empty by name and empty by body. Every `EASConsumeBoss*` skill — the Omega tentacles, Bonked, the Stalker orb summon, the Uber beam, the Omega tentacle slam — resolves to this one class, so all of their content is animation timing plus per-level stats.

### 3.9 `EmptyActionSpell2` and `GeometryMortars` — no constructor

`action.EmptyActionSpell2` and `action.GeometryMortars` both exist in `resource_entity` with **zero** `resource_link` rows (`read-in-build`). `EmptyActionSpell2` is not used by any Eater skill, so the gap does not block the report; `GeometryMortars` likewise. Recorded because "no constructor" is a finding, not an omission.

### 3.10 `Melee` — three constructors, one ActionType

`action.Melee` has three `implemented-by` rows: slot 0 `0x141243eb0`, `0x141248ce0`, `0x141248d30`, with anchors `0x141acc82f`, `0x1419c065d`, `0x1412cd331`. The one at `0x141acc820` writes `param_1[99] = &PTR__guard_check_icall_14323f878`, `param_1[100] = &PTR_FUN_143241cf0` and returns (`read-in-disassembler`). Melee reach and damage come from the monster's own stats, consistent with the `Second native melee range consumer with the same flag9807 guard` symbol already in the address index.

### 3.11 `MavenRotatingBeams` — the control case

Read to test the pattern the task described. It is **the same shape** as `GeometrySpell`: slot 0 `0x1413456a0` destroys a vector at `+0x318` and chains to the shared base destructor `0x141242840`. Confirmed, and it is not an Eldritch skill.

## 4. Where the numbers actually are

Each class reads one `.dat` table (`read-in-build`, `client.db`):

| Table | Rows | Named columns |
|---|---|---|
| `GeometryAttack` | 1360 | `Id`, `Animation`, `HitEffect`, `GeometryChannel`, `ExecuteGeal`, `GroundEffect`, `MonsterVariety`, `BuffDefinition`, `BuffValues` |
| `GeometryTrigger` | 490 | `Id`, `GrantedEffect`, `Animation`, `GroundMarker`, `MiscAnimated`, `Stats`, `StatValues` |
| `SpawnObject` | 151 | `Id`, `MiscObjects` |
| `SingleGroundLaser` | **13** | `Id`, `MiscBeams`, `MiscAnimated`, `MiscBeamsPulse`, `MiscAnimatedPulse` |
| `GeometryChannel` | 35 | `Id`, `AnimationStart`, `AnimationEnd`, `MiscAnimated`, `MiscAnimated2`, `EPKFile` |
| `GeometryProjectiles` | 112 | `Id`, `Projectile`, `GeometryChannel` |

**Most geometry columns are still unlabelled `__colN`.** `SingleGroundLaser` has thirteen rows and none is named for the Eater, so the boss's laser row is reached at runtime rather than by name. This is the concrete reason the report cannot yet quote "beam length = N metres" from the tables alone.

`GeometryTrigger` does expose `GrantedEffect`, and it links back for several Eater effects:

| GeometryTrigger `_row` | `Id` | GrantedEffect | Effect |
|---|---|---|---|
| 288 | 315 | 7380 | `GSConsumeBossPizzaSpin` |
| 290 | 317 | 9726 | `EGConsumeBossWallDestroy` |
| 289 | 316 | 9885 | `SOConsumeBossWall` |
| 300–303 | 327–330 | 9887 | `SOConsumeBossBigTentacle` |
| 304 | 331 | 9888 | `SOConsumeBossBigTentacle2` |
| 309 | 336 | 9889 | `SOConsumeBossBigTentacleUber` |
| 292, 306, 310 | 319, 333, 337 | 3608 | `SSMAtlasInvadersConsumeBossTentacles` |

All `read-in-build`. Note what is **absent**: there is no `GeometryTrigger` row whose `GrantedEffect` is `GTConsumeBossTentacleDonut` (`_row` 10250) or any `Pattern1..5` (10259–10263). Those rows exist in the table, so the donut's trigger is selected through a column other than `GrantedEffect` — see §6.

## 5. RTTI names the entry points

Recovered from the `decomp.db` string table (`read-in-build`). These are the only place the per-frame methods are named:

| Descriptor | Symbol | What it tells the report |
|---|---|---|
| `0x1444f9800` | `Actions::SingleGroundLaser::FrameMove(float)` | the laser updates **per frame** with delta time |
| `0x1444f8540` | `Actions::SpawnObject::SpawnNewObject(Animation::StandardEvent const&)` | objects spawn **on an animation event**, not on a timer |
| `0x1444f7090` | `Actions::GeometryAttackBase::Execute(Animation::StandardEvent const&)` | slam hits fire from animation events |
| `0x1444f6a90` | `Actions::GeometryAttackBase::GenerateCallback` | returns `std::function<void(GameObject&, Location const&)>` |
| `0x1444f7560` | `Actions::GeometryAttackBase::GenerateHitCallback` | separate hit-callback generator |
| `0x1444f76b0` | `Actions::GeometryAttackBase::GenerateGEALCallback` | GEAL (scripted) callback |
| `0x1444f74f0` | `Actions::GeometryAttackBase::Deserialise(Utility::BufferStreamIn&)` | the geometry is **streamed from the server** |
| `0x1444d87f0` | `Actions::FlameDashClient::PlaceGroundFireInLine(Location const&, Location const&, float)` | the line-of-fire placement idiom |

`Animation::StandardEvent` as the parameter type is the important structural fact: **damage-event timing is animation-driven, not tick-driven.** Any report stating "the beam ticks every N ms" must source N from the animation clip or the stat set, never from these classes.

A separate class exists for channelled beams — `GeometryChannelBase::StartChannelling / EndChannelling / CancelChannelling / Update / Serialise: No action set` (`read-in-build`, e.g. `0x1434c9c8`).

## 6. Fight-level code

| Address | Name / finding | Evidence |
|---|---|---|
| `0x141731a60` | Ruleset 112 `MavenBossFightRules` (`S→C 0x001e` ring strings, `S→C 0x02c9` sub-ids 0/1/2) — already documented in `address-index.md:370` | `read-in-build` |
| `0x1407b9ee0` | `uses the AtlasPrimordialBosses table (11 calls)` — `address-index.md:368` | `read-in-build` |
| `0x140c78140` | Eldritch Altar UI (`0x02bb` `BaseData` 12 `int32[]` mod choices), `address-index.md:369` | `read-in-build` |

**The Eldritch fight's ruleset handler was not found.** The query for symbols matching `Primordial` / `Eldritch` / `Tangle` / `Consume` returns no ruleset handler — only the table consumer `0x1407b9ee0` and the altar UI. So the Maven side has a named ruleset and the Eldritch side does not yet; that is a gap in the database, not a difference in the client.

### The two string searches, and what their emptiness means

- `strings "ConsumeBoss"` → **0 strings** (`read-in-build`). The client carries no identifier for this boss. Its identity is rows in `GrantedEffects` and the `ActionType` HASH16, nothing in code.
- `strings "tangle"` → **34 strings** (`read-in-build`), none related: UI art paths (`TangledItemSymbol`, `AtlasAltar/BottomIconPlayerTangled`), atlas passive `as_mastery_tangle_2`, Vulkan's `vkCmdSetDiscardRectangle*`, and coincidental matches inside `Rectangle` (`DiscorectangleSlam`, `MortarInRectangle`, `RectangleMortarWithRotatingOrbs`). **`GSTangleUltimateNuke` has no string in the client.**

The first result is the useful one: because there is no `ConsumeBoss` literal, a future search for this boss's code must go through the data tables, never through strings.

## 7. Not established

Each gap, with the evidence that would settle it.

1. **What the stat integers mean** — `0x168`, `0x7b1`, `0xcb2`, `0x19e2`, `0x1921`. They are **not** `Stats._row` indices: row 360 is `buff_effect_duration`, 1969 is `physical_damage_reduction_rating_+%_while_not_ignited_frozen_shocked`, 3250 is `enemy_aggro_radius_+%`, 6433 is `trigger_skill_restriction`, 6626 is `walk_emerge_height_offset` — none fit a laser. They are also not low 16 bits of `Stats.HASH32`. *To settle:* find the vtable implementation of the object `FUN_141940aa0` returns (called as `(*vtbl)(obj, int)`) and read which array it indexes; or cast `ConsumeBossDoomLaser` once live and dump `+0x344/+0x348/+0x350` beside that effect's `GrantedEffectStatSets` values — agreement names the stats immediately.

2. **The bodies of `FrameMove`, `SpawnNewObject` and `GeometryAttackBase::Execute`.** The RTTI descriptors name them but give no VA: `decomp.db.string_ref` has no row for those descriptors and `dataref` records only the vtable writes. *To settle:* read the vtable arrays at `0x14352b488`, `0x143388838`, `0x1433fc928` straight out of the PE with `scripts/re/static/pe.py`'s `read()`, skip slot 0 (destructor), and follow slots until the signature matches `(float)` or `(Animation::StandardEvent const&)`.

3. **The Eater's own `GeometryTrigger` row.** `GeometryTrigger.GrantedEffect` links several Eater effects (§4) but **not** `GTConsumeBossTentacleDonut` or `Pattern1..5`, although those rows exist. *To settle:* dump `GeometryTrigger.__col3..__col47` for all 490 rows and match the row indices that `EffectDrivenSkill` points back at, or find the column the loader uses to range-bound the trigger rows.

4. **Ring and spoke geometry** — donut radius, tentacle count for `Pattern1..5`, angle per spoke, tick interval, damage-event timing. *To settle:* read the unlabelled `GeometryTrigger.__colN` columns **together with** `GrantedEffectStatSets` rows 10233/10234/10242–10248 for the same effect; the two sides should line up.

5. **Whether the `Uber` variants differ in geometry or only in damage.** *To settle:* column-by-column diff of `GrantedEffectStatSets` 10233 vs 10234 and 10242 vs 10247, then confirm with one live cast.

6. **The 26-byte table key at `0x143372c70`** for `SingleGroundLaser`. Length `0x1a` fits `data/SingleGroundLaser.dat` exactly, but the string table has no row at that VA, so it is **inferred, not read**. *To settle:* read 26 bytes at VA `0x143372c70` from the PE and compare.

7. **Whether `0x141242840` is the destructor or the constructor** of the shared base. It behaves as a destructor (it is what the child destructors chain into, and it is vtable slot 0), but the task brief called it "the shared base ctor". Whichever the project settles on, the child side is unambiguous: `0x1419e9b10` is the constructor that receives the HASH16.
