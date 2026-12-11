# D — The Maven's action classes (3.29.3c, build 327984)

Read out of `F:\LxClient\Game.patched.exe` through `data/decomp.db`
(`scripts/re/re_db_decomp.py`) and `data/re.db`, cross-referenced with
`data/client.db` tables `ActionTypes` / `ActiveSkills`.

Evidence classes used below: `read-in-disassembler` (I read the instructions /
decompiled body, VA cited), `read-in-build` (a client table row), `not-established`.

---

## 0. Two corrections to the brief, established first

### 0.1 `resource_link.implemented-by.to_va` is not the constructor

`scripts/re/static/actctors.py` documents the pairing it produces: find the
`mov edx,<HASH16>` site, take the **nearest following** RIP-relative `lea`, then
`ctor` = **vtable slot 0**. In MSVC a class with a virtual destructor puts the
*scalar deleting destructor* in slot 0, and every body here has exactly that
shape:

```
longlong FUN_1413456a0(longlong param_1, ulonglong param_2)   // 0x1413456a0
{
  FUN_14134d020((longlong *)(param_1 + 0x318));   // destroy member
  FUN_141242840(param_1);                        // destroy base subobject
  if ((param_2 & 1) != 0) { thunk_FUN_142c8ca30(param_1); }   // operator delete(this)
  return param_1;
}
```
(`read-in-disassembler`, 0x1413456a0)

So `to_va` is the class's *deleting destructor*. It does name the class — via the
vtable it belongs to — but it contains no action logic. The anchors are real: I
read the bytes back from the PE,

| action | anchor | bytes | instruction |
|---|---|---|---|
| `action.MavenRotatingBeams` | 0x141bc1c80 | `ba 73 d3 00 00` | `mov edx, 0xd373` |
| `action.MavenMemoryGame` | 0x141bc0b7f | `ba 7e f1 00 00` | `mov edx, 0xf17e` |
| `action.MavenBrainChargeBeam` | 0x14198242d | `ba 95 17 00 00` | `mov edx, 0x1795` |
| `action.MavenBrainChargeBeam` | 0x14127a43d | `ba 95 17 00 00` | `mov edx, 0x1795` |
| `action.TriggerCascade` | 0x1419c4e01 | `ba 4f a3 00 00` | `mov edx, 0xa34f` |

(`read-in-disassembler`, byte-exact). Note 0x141bc1c80 lies in `.text` but inside
no `.pdata` root function (`re_db_decomp.py at` → "no function"), which is why the
HASH16 → class step has to be done by scanning rather than by reading a body.

Because the pairing is "nearest `lea` after the immediate", the two rows for
`MavenBrainChargeBeam` are not two constructors of one class: one of them is a
folded stub, see §2.3.

### 0.2 Fifteen of the requested names do not exist in this build

`ActionTypes` has **1,351** rows and exactly **three** Maven-specific ones
(`read-in-build`, `data/client.db`):

| row | Id | HASH16 | ActiveSkills row | skill id |
|---|---|---|---|---|
| 1098 | `MavenBrainChargeBeam` | 0x1795 | 1695 | `maven_brain_charge_beam` |
| 1099 | `MavenRotatingBeams` | 0xd373 | 1696 | `maven_rotating_beams` |
| 1100 | `MavenMemoryGame` | 0xf17e | 1697 | `maven_memory_game` |

Adjacent rows are unrelated (`TrackingSlam`, `BeamAura`, `ToggleBuff`, `ChainGrab`,
`BloodTendrils`, `BloodSurge`), so this is not a truncated read.

Absent from `ActionTypes` **and** from `ActiveSkills` — no row, therefore no
constructor, therefore nothing to read:

`MavenCircleSlam`, `MavenProjectile`, `MavenLaserBarrage`, `MavenCollapseVolatiles`,
`MavenSuperFireProjectile`, `TeleportMaven`, `MavenBrainIonCannon`,
`MavenBrainVoidsand`, `MavenBrainDeceleratingProjectile`,
`MavenBrainProjectileBarrage`, `MavenBrainBeamBlast`,
`MavenBrainLargeProjectileBarrage`, `MavenBrainSmallProjectileBarrage`,
`MavenOrbSuicideExplosion`, `MavenVolatileExplodeNoCast`.

Absent from the generic set too: `Beam`, `BeamBarrage`, `CircleSlam`,
`SpellProjectile`, `SpawnVoidSand`, `MemoryGame`, `CameraShake`. Only
`TriggerCascade` exists.

**What this means in the fight:** the whole Maven encounter in this build is
built out of these three action classes plus generic ones. There is no
"laser barrage class", no "voidsand class", no "volatile explode class" — the
fight's variety has to come from data (which action a skill row names, and the
packet a server sends the class), not from distinct per-skill client classes.
A port that looks for `MavenLaserBarrage` in the exe will never find it.

---

## 1. Inventory

`size` is the deleting-destructor body size; `object` is the class size where the
clone path proves it.

| action | slot-0 VA | size | vtable | object | evidence | what it constructs |
|---|---|---|---|---|---|---|
| `action.MavenRotatingBeams` | 0x1413456a0 | 67 B | 0x1432d4950 | 0x360 | read-in-disassembler | a beam renderer driven by a server packet: N beams at per-beam angle offsets, spun by a speed field, overtime 1.0 s |
| `action.MavenMemoryGame` | 0x141bc0be0 | 67 B | 0x143539900 | ~0x348 | read-in-disassembler | a symbol-recall runner over a vector of 4-byte symbol ids, one symbol per 1.0 s, then a completion struct (tag 0x36) |
| `action.MavenBrainChargeBeam` | 0x141342ff0 | 142 B | 0x1432cf928 | ≥0x358 | read-in-disassembler | an immediate single beam at a fixed −110°, repeated off a 0.5 s timer, one hit application per collected target |
| `action.TriggerCascade` | 0x141c619e0 | 67 B | 0x14355c9c0 | 0x380 | read-in-disassembler | the generic delayed-trigger wrapper (9 u32 + flag over the wire), fires once its timer expires |

Vtable attribution is independently confirmed: the copy-constructors write the
base vtable, then the derived one —
`*param_1 = &PTR_FUN_1432d4950` at 0x141345470 for RotatingBeams and
`*puVar1 = &PTR_FUN_14355c9c0` at 0x141c61880 for TriggerCascade
(`read-in-disassembler`).

---

## 2. The three Maven classes

The class-specific vtable slots are found by diffing each class's table against
the shared 0x141bc… action pattern; the entries that differ are the class's own
overrides. Slot numbers are decimal, byte offset on the `this` vtable is slot×8.

### 2.1 `action.MavenRotatingBeams` — the rotating beam wall

**Constructor / clone.** Slot 0 is the deleting destructor 0x1413456a0; the real
constructing function is the clone **0x141345430**, which allocates the object and
chains to **0x141345470**:

```
puVar1 = (undefined8 *)FUN_142c8cb50(0x360, ...);      // 0x141345430: object is 0x360 bytes
puVar1 = FUN_141345470(puVar1, param_1);               // 0x141345430
...
*param_1 = &PTR_FUN_1432d4950;                          // 0x141345470: install vtable
param_1[0x15] = &PTR_FUN_14323e408;                     // this-adjust table
param_1[99] = 0; param_1[100] = 0; param_1[0x65] = 0;   // 0x141345470: empty beam vector
uVar2 = (*(longlong *)(param_2 + 800) - *(longlong *)(param_2 + 0x318)) / 0x30;   // element stride 0x30
```
(`read-in-disassembler`, 0x141345430 / 0x141345470)

**Field layout** (copy-ctor 0x141345470):
`+0x318/+0x320/+0x328` begin/end/capacity of a vector of **0x30-byte beam
records**; each record = 5 refcounted handles then `+0x28` dword, `+0x2c` dword.
Then `+0x330` (8 B), `+0x338`, `+0x33c`, `+0x340`, `+0x344`, `+0x348`, `+0x34c`,
`+0x350`, `+0x354` (dwords/floats) and bytes `+0x358`, `+0x359`.

**The geometry is a server packet, not a constant.** 0x141bc2610 deserializes it
with a bounds-checked cursor; on underflow it calls `FUN_142ce6a40` (an abort,
`DAT_143a5c5c0`):

```
*(undefined4 *)(param_1 + 0x338) = *(undefined4 *)(lVar5 + *plVar3);   // 0x141bc2610 u32 -> +0x338
*(undefined4 *)(param_1 + 0x33c) = *(undefined4 *)(lVar4 + *plVar3);   // u32 -> +0x33c (timer)
*(undefined1 *)(param_1 + 0x358) = *(undefined1 *)(lVar4 + *plVar3);   // byte -> +0x358 (phase)
*(undefined1 *)(param_1 + 0x359) = *(undefined1 *)(lVar4 + *plVar3);   // byte -> +0x359 (direction)
bVar1 = *(byte *)(lVar5 + *param_2);                                   // BYTE -> beam count
uVar8 = (ulonglong)bVar1;                                              // resize vector to count
... for each record: read u32 -> +0x28, read u32 -> +0x2c
```
(`read-in-disassembler`, 0x141bc2610)

Wire order: `u32 +0x338`, `u32 +0x33c`, `byte +0x358`, `byte +0x359`,
`byte beamCount`, then `beamCount × (u32 +0x28, u32 +0x2c)`.

**Per-frame tick** 0x141bc1f60 `(this, float dt)`:

- gate `if (*(char *)(this + 0x11e) == '\0') return;` — inactive until flagged.
- countdown at `+0x33c`, and when it expires the period is **1.0 s**:
  `*(float *)(this + 0x33c) = fVar13 + 1.0;` then `(**(code **)(*param_1 + 0x4f0))(param_1);`
  (slot 78).
- direction flag decides the sign: `+0x359 != 0` → `timer += dt`, else `timer -= dt`
  and on expiry `timer = 0` + slot 0x4f8 (slot 79).
- spin angle = `*(float *)(param_1 + 0x69) * *(float *)((longlong)param_1 + 0x33c)`
  — i.e. **speed (+0x348) × elapsed timer**, plus base `*(float *)(param_1 + 0x67)`
  (+0x338) plus per-beam offset `*(float *)(lVar12 + 0x28)`.
- jitter per beam, ±20°:
  `fVar14 = (((float)uVar4 + (float)uVar4) - 1.0) * 20.0;` (0x141bc1f60)
- two of the three emitted rotations use `-(jitter + *(float*)(this + 0x350))` and
  `-(jitter + *(float*)(this + 0x354))`; the third uses a literal
  `FUN_1400f0da0(auStack_e0, 0, 0xc2c80000)` = **−100.0°** (0x141bc1f60).
- each beam record then issues **two** `FUN_141bc4d50(..., 54.347824, &plStack_148)`
  calls — `54.347824` (f32 `0x4259642c`) is that helper's fourth argument, twice per
  record (0x141bc1f60).
- collected targets are drained through slot 0x500: `(**(code **)(*param_1 + 0x500))(param_1, *puVar5);`

**Constants recovered:** period **1.0 s**; jitter **±20.0°**; one of three beams
fixed at **−100.0°**; beam-record stride **0x30**; beam length/scale argument
**54.347824**; object **0x360** bytes.

**What this means in the fight.** The rotating-beams pattern is *data*: the server
picks how many beams there are and where each one sits (`+0x28` offset, `+0x2c`
secondary angle) and how fast they spin (`+0x348` speed, `+0x338` base). The client
contributes only the −100° third beam, the ±20° wobble, and the 1.0 s cadence. So a
server port gets the look and the danger of this attack by sending a correct
packet — a port that tries to hardcode "6 beams at 60° apart" is inventing
something the client does not claim.

### 2.2 `action.MavenMemoryGame` — the symbol-recall sequence

**Constructor.** Slot 0 = 0x141bc0be0 (deleting destructor). It differs from
RotatingBeams' only in how the `+0x318` member is built:

```
FUN_140132ae0((longlong *)(param_1 + 0x318));   // 0x141bc0be0
FUN_141242840(param_1);                        // base
```
(`read-in-disassembler`, 0x141bc0be0). The descriptor itself carries no pattern.

**Tick** 0x141bc0e10 `(this, float dt)` — two modes:

```
if ((*(char *)((longlong)param_1 + 0x33e) == '\0') ||
   (*(char *)((longlong)param_1 + 0x33f) != '\0')) {        // replay / finished
  ...
  fVar5 = (1000.0 / (float)iVar2) * param_2 * ((float)(int)param_1[0x67] + 1.0)
          + *(float *)((longlong)param_1 + 0x334);
  *(float *)((longlong)param_1 + 0x334) = fVar5;
  if (1.0 <= fVar5) { (**(code **)(*param_1 + 0x500))(param_1);
                      (**(code **)(*plVar3 + 0x78))(plVar3,0x7e,1,0,0); }
} else {                                                     // live sequence
  fVar5 = param_2 + *(float *)((longlong)param_1 + 0x334);
  *(float *)((longlong)param_1 + 0x334) = fVar5;
  if (1.0 <= fVar5) {
    uVar1 = *(uint *)(param_1 + 0x66);
    *(float *)((longlong)param_1 + 0x334) = fVar5 - 1.0;      // 1.0 s per symbol
    if ((ulonglong)uVar1 < (ulonglong)(param_1[100] - param_1[99] >> 2)) {
      *(uint *)(param_1 + 0x66) = uVar1 + 1;
      (**(code **)(*param_1 + 0x4f0))
          (param_1,*(undefined4 *)(param_1[99] + (ulonglong)uVar1 * 4));   // emit symbol[i]
    } else { ... alStack_68[0] = 0x36; ... FUN_141ea0c60(plVar3,alStack_68,...);
             *(undefined1 *)((longlong)param_1 + 0x33f) = 1; }             // done
  }
}
```
(`read-in-disassembler`, 0x141bc0e10)

- the sequence is the vector at `+0x318`/`+0x320` with **element stride 4 bytes**
  (`param_1[100] - param_1[99] >> 2`) — a vector of 4-byte symbol ids.
- index at `+0x330`; one symbol is emitted per **1.0 s** accumulator tick
  (`fVar5 - 1.0`, threshold `1.0 <=`).
- playback rate multiplier is `*(float *)(this + 0x338) + 1.0` for the replay path.
- on exhaustion: builds a struct whose first word is **0x36 (=54)** and whose float
  fields are `0x3f800000` (1.0) and `0xbf800000` (−1.0), calls `FUN_141ea0c60`, sets
  finished `+0x33f = 1`.
- the replay path pings component id **0x7e (126)** through the entity's vtable+0x78.

**Constants recovered:** **1.0 s per symbol**; symbol width **4 bytes**;
completion struct tag **0x36 (54)**; replay event id **0x7e (126)**; rate bias **+1.0**.

**What this means in the fight.** The memory game does not generate a pattern: it
*plays back* a symbol list it is given, at a fixed 1 s/symbol, and then fires one
completion event. Everything the player sees or fails — which symbol, how many,
what order — is server-side data in that vector. The class owns the cadence and the
"sequence finished" edge, nothing else.

### 2.3 `action.MavenBrainChargeBeam` — the single instant beam

**The two `implemented-by` rows.** 0x141242e50 is a 52-byte body that is just
`base-destroy; if (flags & 1) operator delete`:

```
FUN_141242840(param_1);
if ((param_2 & 1) != 0) { thunk_FUN_142c8ca30((undefined8 *)param_1); }
return param_1;
```
(`read-in-disassembler`, 0x141242e50)

That exact address appears as **slot 0 of ~60 different vtables** (I scanned
`.rdata` for the qword and collected every hit), including slot 163 of
`MavenMemoryGame`'s own table. MSVC folds identical trivial destructors, so
0x141242e50 is a **shared stub that names no class**; it must not be used as
"MavenBrainChargeBeam's constructor". The class-bearing row is 0x141342ff0, which
writes its own vtable:

```
*param_1 = &PTR_FUN_1432cf928;              // 0x141342ff0: MavenBrainChargeBeam vtable
param_1[0x15] = &PTR_FUN_14323e408;         // this-adjust
FUN_141343e40((longlong)param_1);
FUN_141ec9800(param_1 + 0x65); param_1[0x65] = 0;    // +0x328 handle, zeroed
FUN_141ec9800(param_1 + 100);  param_1[100] = 0;     // +0x320 handle, zeroed
FUN_141242840((longlong)param_1);
```
(`read-in-disassembler`, 0x141342ff0)

**Setup** 0x1413430a0 `(this, …, targetList)` — this is where the beam is actually
cast once, and it carries the distinguishing constants:

```
if (((char)param_1[99] != '\0') && (*(char *)((longlong)param_1 + 0x319) == '\0')) {
  (**(code **)(*param_1 + 0x4f0))();                        // notify/enter
  pfVar4 = (float *)FUN_1400f0da0(&iStackX_18,0,0xc2dc0000); // angle = -110.0
  ...
  FUN_141bc4d50(param_4, ..., 108.69565, &plStack_78);       // one beam
  for (lVar5 = lStack_58; lVar5 != lVar2; lVar5 = lVar5 + 8) {
    (**(code **)(*param_1 + 0x4e8))(param_1);               // one hit per target
  }
```
(`read-in-disassembler`, 0x1413430a0)

- **one beam**, at a literal **−110.0°** (`0xc2dc0000`).
- target collection is a list walked with **8-byte stride**, and slot 0x4e8 is
  invoked once per entry — hit application is per target, not per frame.
- the length/scale argument is **108.69565** (`0x42d9642c`) — exactly **2 ×**
  the 54.347824 used by RotatingBeams.

**Tick** 0x141bc33d0 `(this, float dt)` — three independent timers:

```
if (*(char *)((longlong)param_1 + 0x324) != '\0') {
  if (*(char *)((longlong)param_1 + 0x325) == '\0') {
    fVar1 = *(float *)(param_1 + 99);                        // +0x318 charge/life timer
    ... if (fVar1 - param_2 <= 0.0) { slot 0x4f8 }
  } else {
    fVar1 = *(float *)(param_1 + 100);                       // +0x320 repeat timer
    ... if (fVar1 - param_2 <= 0.0) { slot 0x4e8;
                                      *(float *)(param_1 + 100) =
                                          *(float *)(param_1 + 100) + 0.5; }   // 0.5 s
    fVar1 = *(float *)((longlong)param_1 + 0x31c) - param_2;  // +0x31c total timer
    ... if (fVar1 <= 0.0) { slot 0x500; ... end }
  }
}
```
(`read-in-disassembler`, 0x141bc33d0)

**Constants recovered:** beam angle **−110.0°**; scale/length **108.69565**;
repeat period **0.5 s** (`+ 0.5`); **one** beam per cast; one hit application per
collected target (8-byte stride).

**Completion code** 0x141343270 `(this, byte variant)`:

```
auStack_58[0] = (ulonglong)((param_2 ^ 1) * 2 + 0x43);
```
(`read-in-disassembler`, 0x141343270) → **0x43 (67)** for `variant==1`, **0x45 (69)**
for `variant==0`: a *paired* end-of-beam event whose two values track the variant.

**Packet** 0x141343420 reads a nested action first, then `byte → +0x318`,
`byte → +0x319`, and sets `+0x330 = 1` (`read-in-disassembler`).

**What this means in the fight.** This is the "charge up, then shoot one laser
straight in a fixed direction and clip whoever is in it" action: geometry is a
single −110° beam whose *view* is twice the scale of the rotating-beam family,
with a 0.5 s repeat window and per-target hit application. Its length in time is
not in the class — `+0x318`/`+0x31c` come off the wire.

### 2.4 `action.TriggerCascade` — the generic delayed trigger

Not Maven-specific, but it is the only one of the requested generic building
blocks that exists, and it is the mechanism her other skills would be staged with.

**Object layout / clone** 0x141c61880 allocates **0x380** bytes, installs
`&PTR_FUN_14355c9c0`, and copies a record of fields:

```
puVar1 = (undefined8 *)FUN_142c8cb50(0x380, ...);            // 0x141c61880
*puVar1 = &PTR_FUN_14323e928;  puVar1[0x15] = &PTR_FUN_14323e408;
*puVar1 = &PTR_FUN_14355c9c0;                                // TriggerCascade vtable
*(undefined1 *)(puVar1 + 99) = *(undefined1 *)(param_1 + 0x318);
*(undefined4 *)((longlong)puVar1 + 0x31c) = ...;             // +0x31c
*(undefined4 *)(puVar1 + 100) = *(undefined4 *)(param_1 + 800);       // +0x320
... +0x324, +0x32c, +0x334, +0x33c, +0x340, +0x344, +0x345, +0x348, +0x34c, +0x354, +0x360
FUN_140197fa0(puVar1 + 0x6d, (longlong *)(param_1 + 0x368));
```
(`read-in-disassembler`, 0x141c61880)

**Wire format** — a matched write/read pair, 9 u32 then a flag byte (then either a
nested object or 6 more u32):

```
serializer 0x141c62f20 writes: +0x32c +0x330 +0x334 +0x338 +0x33c +0x340
                               +0x324 +0x328 +0x348, then byte +0x318;
                               if (byte == 0) nested object else
                               +0x31c +0x320 +0x34c +0x350 +0x354 +0x358
deserializer 0x141c631a0 reads exactly the same nine, in the same order
```
(`read-in-disassembler`, 0x141c62f20 / 0x141c631a0)

**Tick** 0x141c627c0 `(this, float dt)`:

```
if ((((char)param_1[99] != '\0') && (0.0 < *(float *)(param_1 + 100))) &&
   (fVar1 = *(float *)(param_1 + 100) - param_2, *(float *)(param_1 + 100) = fVar1, fVar1 <= 0.0))
{ FUN_141c62620(param_1); ... end }
```
(`read-in-disassembler`, 0x141c627c0) — gate `+0x318`, one countdown at `+0x320`,
one fire, one end. A second tick 0x141c64140 does the same on `+0x3c0` with slot
0x580 (`read-in-disassembler`).

**What this means in the fight.** Every delayed/staged beat of the encounter —
"the slam lands N seconds after the telegraph" — is this class: the delay is the
`+0x320` u32 the server sends, and the class itself has no opinion about what
fires. There is no cascade count in the code; a "barrage of N" is N separate
trigger objects, spawned by data.

---

## 3. Not established

| item | why | what would settle it |
|---|---|---|
| the 15 absent `Maven*` action classes, and `Beam` / `BeamBarrage` / `CircleSlam` / `SpellProjectile` / `SpawnVoidSand` / `MemoryGame` / `CameraShake` | no `ActionTypes` row and no `ActiveSkills` row in this build (§0.2) | a build whose `ActionTypes` contains them; or the server's own skill table if the fight is staged from data |
| beam **count**, per-beam **angles**, **spin speed** for RotatingBeams | all read from the packet in 0x141bc2610; no constant exists in the body | capture the actual packet the server sends, or read the skill's `GrantedEffectsPerLevel` stats through the stat bridge |
| memory-game **symbol list** and its **length** | the vector is filled elsewhere; 0x141bc0e10 only consumes it | find the producer that fills `+0x318` (not among the class's own vtable slots) |
| `MavenBrainChargeBeam` **charge duration** and total life | `+0x318` / `+0x31c` timers are wire fields (0x141343420) | the packet |
| RotatingBeams `+0x348` **spin speed** default | written only by the copy-ctor from a source object; no literal in any body I read | the constructor that allocates a fresh (non-copied) instance, or the packet |
| `TriggerCascade` **what the cascade is** | 0x141c62620 (the fire) was not read; cascade count/targeting lives there or downstream | read 0x141c62620 |
| `action.MavenBrainChargeBeam` object size | no clone path (slot 138 is the shared `return 0` stub 0x1400ecff0); fields run to at least `+0x358` | the allocating constructor |
| `MavenMemoryGame` object size | clone slot 138 is the same `return 0` stub | the allocating constructor |
| `FUN_141bc4d50`'s 4th float (54.347824 / 108.69565) **meaning** | it is consistently the beam-scale argument, but the callee was not read | read 0x141bc4d50 |
| `FUN_1419ea0e0` / id `-0x2c8d` / `0x528b` gate at slot 38 (0x141bc1ea0) | reads a monster/marker id; I did not resolve which | the `MonsterVarieties`/component table for −0x2c8d (−11405) and 0x528b (21131) |

---

## 4. Method notes (so the next reader can re-check)

* vtable addresses were found by scanning `.rdata` for the slot-0 qword returned by
  `re.db`, then dumping slots with `scripts/re/static/pe.py`'s `Pe.vtable`. That
  helper stops at the first non-code slot, but `.rdata` here has tables back to
  back, so it overran (RotatingBeams' table is ~161 slots; reading to 200 walked
  into the next table — visible where slot 162 repeats the slot-1 pattern).
  Treat the first ~161 slots as the class's.
* `Pe.vtable` overrun also means a "slot 163 = 0x141242e50" reading inside
  MemoryGame's table is *past* that class's own entries; the shared-stub evidence
  rests on the separate `.rdata` qword scan, not on that one hit.
* Slot-to-role assignments used above (0x4e8, 0x4f0, 0x4f8, 0x500, 0x580) are the
  literal byte offsets in the decompiled `(**(code **)(*param_1 + 0xNNN))` calls.
