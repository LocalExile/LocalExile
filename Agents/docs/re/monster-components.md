# Monster components: the deserializer the monster class never had, and the varieties that carry something else

A finding from the boss wave of 2026-12-03, phases 0 and 3. Read against the Path of Exile
**3.29.3c** client (build 327984, `Client/Game.patched.exe`, sha256
`f98b0d4dbdb4a7a19859fa210eea4012e6ed5a7e7046fed94db3e7ecc947c060`). Every address below was read in that
binary; the evidence class is stated per claim.

## Phase 0 — the monster component's deserializer

### The answer

**The `Monster` component reads nothing.** Its slot 17 is the shared empty `ret` stub, and the database
row was blank because the summary generator had nothing to attach, not because a deserializer was missing.

The component's own class vtable is `0x1435b33d8` (the index already names it *"Monster component (slot 17
`ret`)"*). Its slot 17 (`+0x88`) holds `0x1400f1180`, and the bytes there are `c2 00 00` — a bare `ret`.
Slot 20 (`+0xa0`) holds the same stub. The vtable has exactly one reference in the whole binary, the
factory that installs it:

```
0x141e763be  48 8d 0d 13 d0 73 01        lea rcx, [rip+0x173d013]   ; -> 0x1435b33d8
```

`0x141ec4a40` — the function that walks a type's component list and calls slot 17 (`+0x88`) on each
component in order — is the only caller of that slot. When the client reaches the `Monster` component of a
monster, it calls a function that returns immediately and consumes zero bytes.

The factory `0x141e76390` builds the component instead from the owner and the type:

```
plVar1 = FUN_141e49dd0(0x1445c70b0, 0x20);   // 0x20 bytes from the Monster pool
plVar1[1] = param_2;                          // +0x08 the owner
*(uint8 *)(plVar1 + 2) = 0;                   // +0x10 a flag
*plVar1 = &PTR_FUN_1435b33d8;                 // +0x00 the class vtable
plVar1[3] = param_1;                          // +0x18 the monster type
if (*(int *)(param_1 + 0x20) == 0)            // the type's level
    FATAL("Creating monster with no level");
```

So the `Monster` component is a **runtime marker**, not a wire payload: it holds the type pointer, and the
level rides in the type, not in the blob. The type path carries the level as a suffix —
`"<variety Id>@<level>"` — and the type's own reader (slot 9 of the *type* vtable `0x1435b31a8`, function
`0x141e76860`) scans the wide string **backwards** for `'@'` (`0x40`), then parses the number after it with
`0x142d04dac` and stores it at the type's `+0x20` — the same field the factory checks.

### Which field differs from the actor component: none — the shape is different in kind

The brief's comparison was against the read sequence the actor components share:

```
u32 | if … { bytes[var] } | u16 | u8 | if … { u8 → +0x230 | u8 | goto } | u32 | u32 → +0x274 | vcall [vt+0xa0](reader arg 1)
```

That sequence is `0x1421993f0`, the slot 17 of `0x14347a818` (the live `ClientActor` vtable) and of
`0x1435e54f8`. The `Monster` component does **not** read that shape and does not read a variant of it: it
reads **nothing**. So the question "which field differs" has no field answer — the difference is that the
`Actor` component is a wire payload and the `Monster` component is not.

Two consequences worth stating, because they are what a reader of the database would otherwise get wrong:

* **The monster's data is not in the `Monster` component.** It is in the `Actor` component (which every
  monster type carries, and which reads through the sequence above), in `ObjectMagicProperties` (the
  name), and in the type path (the level). A server that wrote "monster bytes" into a `Monster` component
  would push the stream out of step.
* **The `Monster` component still appears in the deserialized list.** `Metadata/Monsters/Monster` merges
  to `Positioned, Stats, ObjectMagicProperties, BaseEvents, Pathfinding, Buffs, Life, Animated,
  Inventories, Actor, Monster` and the read loop covers the first eleven, `Monster` included. It is called;
  it just reads zero bytes. This is why the server's `MonsterObject.Blob()` may write nothing for it.

### Why the database row is blank

`scripts/re/re_db_build.py` fills `deserializer_symbol` and `read_sequence` by matching the component's
primary vtable against the summaries in `Agents/docs/protocol/schema.json`. The schema generator
(`scripts/re/ghidra/ReadSchema.java`) only emits a summary for a vtable whose slot 17 is real code — a
bare `ret` reads nothing and is omitted. `0x1435b33d8` is in that omitted class, so the join found
nothing and both columns stayed empty. The same is true of the other `ret`-slot-17 components the
database lists with an empty read sequence (`ControlZone`, `BaseEvents`, `Pathfinding`, and the rest).

So: **the deserializer is established and it is the shared no-op.** The row is not a hole in the client's
reading; it is a hole in the summary generation, and the fix belongs to the generator's inclusion rule
rather than to a new reader.

### What the client does with the monster component instead

The component's other slots are where its behaviour lives. Slot 11 (`+0x58`, `0x141e79900`) is the
client's own diagnostic dump: it writes `Monster Type: `, `Monster Variety: `, `Parent OT: `, `Level: `
and `Granted Effects: ` into the info stream, taking the values from the type pointer at `+0x18`.
Slots 22 and 23 (`+0xb0` / `+0xb8`, `0x141e7dc70` / `0x141e7dcb0`) are the destructor and factory of the
component's `ObjectMagicProperties` member (the member's own vtable is `0x1435b3740`).

The rest of the vtable is shared defaults, which is the Phase 0 finding in the vtable's own terms: of the
24 slots read, the only ones specific to the monster class are slot 0 (the destructor `0x1415d6e70`) and
slot 1 (`0x141e78c40`, the component lookup by interned key). Slots 2 to 9, 13 to 15, 17, 18, 20 and 21
are the shared `ret`; slot 10 (`0x1400ecff0`) returns zero; slot 16 (`0x1415d6ea0`) and slot 19
(`0x1415d6eb0`) forward to the object's own slots 15 and 18. Five of those shared addresses were unnamed
before this phase and are proposed in the phase directory's `names.jsonl`.

## Phase 3 — the varieties that carry a component other than the monster one

### How the enumeration was done

The merged component list per object type is the client's own model, produced by
`scripts/re/ot_components.py` from the `.ot`/`.otc` files (the merge rule and its four client addresses are
in that script's header). The server's copy of the same table is `data/object-types.json`, and the
variety list is the `MonsterVarieties` client table (10,691 rows).

Every variety resolves to a type: its own `Id` when the client has a type file for it (1,561 varieties),
otherwise its `BaseMonsterTypeIndex` (9,130). The type's chain is walked parent-first, so a component
declared by an ancestor counts.

### The count in the open list does not reproduce

`Agents/docs/protocol/10-chat-and-commands.md` §7 says "the 346 varieties with other components (NPC,
ControlZone, …)". **No reading of the current data produces 346.** What the data actually gives, under
definitions stated so they can be checked:

| Definition | Count |
|---|---:|
| Varieties whose type's **deserialized** list has a component outside the base monster list | **6,181** |
| Distinct types with such a component | 3,449 |
| Varieties whose chain carries a component outside the base list | 6,181 |
| Varieties whose own list carries `NPC` or `ControlZone` | 255 |
| Distinct types with `NPC` or `ControlZone` in the chain | 193 |
| Varieties carrying a *rare* component (outside the base list **and** outside the common `StateMachine` / `DiesAfterTime` / `Transitionable` / `MinimapIcon` / `Preload` / `Functions` / `PlayerClass` set) | **321** |
| Distinct types in that rare group | 252 |
| Varieties the **server cannot serialize** today (see below) | **19** |
| Distinct types the server cannot serialize | 18 |

A subset search over all 21 non-base components (every combination, against both the own list and the
chain, and against both varieties and distinct types) finds **no** subset that yields 346. The figure is
therefore **not-established**: it is not reproducible from `data/object-types.json` and the
`MonsterVarieties` table, and no definition tried lands on it. The nearest defensible readings are the
rare-component group (321) and the server's unsupported group (19).

### The components that actually appear, and what the client does with each

Every component below is a **deserialized** component (it is in the read loop). The client's reader is the
slot 17 of the component's primary vtable; the read sequence is from
`Agents/docs/protocol/schema.md`.

| Component | Varieties | Types | Client reader (slot 17) | Reads | Server writes it? |
|---|---:|---:|---|---|---|
| `StateMachine` | 2,789 | 1,834 | `0x141e42430` | u8 state count, u8 timer count, then per state a compact int + u8 and per timer a u32 + u8 | yes |
| `DiesAfterTime` | 2,380 | 1,083 | `0x141e13180` | reads nothing itself (an indirect call with no data) | yes |
| `Transitionable` | 1,533 | 964 | `0x1421c8e20` | u8 flags (state in the low 7 bits, bit 7 = transitioning) | yes |
| `MinimapIcon` | 482 | 326 | slot 20 `0x141e75c60` (slot 17 forwards) | u8 flags, then u16 and a sub-read under flag bits | yes |
| `Preload` | 256 | 128 | `ret` | nothing | yes (no bytes) |
| `Functions` | 247 | 220 | `ret` | nothing | yes (no bytes) |
| `NPC` | 204 | 157 | `0x141e7b6e0` | u8 → `+0x20` (has dialogue), u8 → `+0x21` | yes |
| `PlayerClass` | 141 | 90 | `ret` | nothing | yes (no bytes) |
| `ControlZone` | 77 | 49 | `ret` | nothing | yes (no bytes) |
| `InteractionAction` | 56 | 42 | `0x141e218a0` | u8 flags; under bit 0x4 a further u8 + u16 | yes |
| `BlightTower` | 31 | 31 | `ret` | nothing | yes (no bytes) |
| `Mercenary` | 26 | 13 | `0x141e74ae0` → `0x141e895a0` | u16 | yes |
| `LimitedLifespan` | 15 | 15 | `ret` | nothing | yes (no bytes) |
| `SectorEvents` | 10 | 10 | `ret` | nothing | partly (see below) |
| `TriggerableBlockage` | 8 | 8 | `0x141e47880` | u8 blocked, then under it a u8 count and that many u8 | yes |
| `DelveLight` | 5 | 5 | `0x1415dab80` | u32, u32, u8, u8, then conditional u32 and a u32 loop | **no** |
| `Timer` | 2 | 2 | `ret` | nothing | yes (no bytes) |
| `BeamController` | 1 | 1 | `ret` | nothing | **no** |
| `Brackets` | 1 | 1 | `ret` | nothing | **no** |

#### Two entries that are parse artefacts, not components

`/*StateMachine` (3 varieties) and `/*DiesAfterTime` (2) appear in the merged lists of five types but
**are not components**:

* Their names are not in the client's own 213-name component type table at `0x142fe6f10` (read through
  `0x14247b130`). A merged list of 10,679 object types contains exactly these two names outside that
  table and no others.
* They come from a `/* … */` block comment. `Metadata/Monsters/LeagueAzmeri/FallenGods/FallenSplit`
  wraps its `StateMachine` block in a comment that runs to `}*/`; the file's `client` block wraps its
  `StateMachine`, `Life`, `Transitionable` and `Animated` blocks in another. The same pattern produces
  `/*DiesAfterTime` in
  `Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBossStalkerOrb`.
* `scripts/re/ot_components.py`'s own tokenizer (`TOKEN` at line 285) strips `//` line comments but not
  `/* … */` blocks, so the comment's opening text becomes a section name. The project's format reader
  `scripts/re/formats/objfile.py`, whose tokenizer does handle `/* … */`, sees **no** top-level section in
  either file.

These five varieties are refused by the server today (`MonsterObject.CanSerialize` rejects any component
name it does not know). The refusal is accidental rather than by design: the correct fix is in the
parser, not in the server.

### The client's behaviour for the three kinds of other component

**`NPC` (204 varieties, 157 types).** The component's own vtable is `0x1435b35d8` (the `NPC`
registration) with slot 17 `0x141e7b6e0` and slot 20 `0x141e7b780`; the `ClientNPC` registration
(`0x140036b10`) shares the same two. Its reader takes two bytes: `+0x20` is the "has NPCTalk rows" flag
and `+0x21` is the "must be alive" byte. The client then offers the monster's NPCTalk rows for dialogue
(see [../protocol/17-npcs.md](../protocol/17-npcs.md)). The server writes it for exactly this reason
(`MonsterObject.Blob()`, `case "NPC"`), writing the two bytes with the dialogue flag and the alive byte.

**`ControlZone` (77 varieties, 49 types).** Both `ControlZone` registrations (`0x140066470` and
`0x1400664d0`) have only bare-`ret` slot 17s — the component reads nothing. Its behaviour is entirely
client-side and comes from the `.ot` block, not from the blob. The server allows it in
`MonsterObject.CanSerialize` as a no-byte component.

**`SectorEvents` (10 varieties, 10 types).** The registration `0x140066fd0` has one vtable
(`0x1435ab920`, 22 slots) whose slot 17 is the bare `ret` — it reads nothing. It is **not** in the
server's `MonsterObject.Extras` set, so the server refuses to serialize the varieties that carry it —
except where a module has opened the lineage. `Modules/Core/Game/GameModule.cs` calls
`MonsterObject.AllowExtraFor("SectorEvents", "Metadata/Monsters/LeagueHeist/NPCAllies/NPCAlliesBase")`,
so the three Heist rogue allies are creatable and the other **seven** are not:

| Variety | Type | Creatable? |
|---|---|---|
| `Metadata/Monsters/LeagueHeist/NPCAllies/HeistLockPick1` | same | yes (Heist lineage) |
| `Metadata/Monsters/LeagueHeist/NPCAllies/HeistCatBurglar1` | same | yes (Heist lineage) |
| `Metadata/Monsters/LeagueHeist/NPCAllies/HeistKurai` | `Metadata/Monsters/LeagueHeist/NPCAllies/HeistAdministrator` | yes (Heist lineage) |
| `Metadata/Monsters/Masters/SanctumNPC` | same | **no** |
| `Metadata/Monsters/Masters/Kirac` | same | **no** |
| `Metadata/Monsters/Masters/KiracReliquary` | same | **no** |
| `Metadata/Monsters/Skeletons/Pirate/BrutalPirateShipmate` | same | **no** |
| `Metadata/Monsters/Skeletons/Pirate/BrutalPirateShipmateStandalone` | same | **no** |
| `Metadata/Monsters/LeagueExpedition/ApparitionBoss/ApparitionExpeditionOrb` | same | **no** |
| `Metadata/Monsters/LeagueExpedition/NPC/ExpeditionDannigOlroth` | same | **no** |

These seven are exactly the "monster that is really an NPC" group the open list hints at — the Masters
(Kirac and the Sanctum NPC), the pirate shipmates and the Expedition NPC and orb.

### The varieties the server cannot serialize today

`MonsterObject.CanSerialize` accepts the base eleven plus a fixed set of extras
(`Transitionable`, `MinimapIcon`, `Preload`, `Functions`, `PlayerClass`, `StateMachine`,
`DiesAfterTime`, `NPC`, `InteractionAction`, `Timer`, `Mercenary`, `TriggerableBlockage`, `BlightTower`,
`LimitedLifespan`) plus `ControlZone` plus whatever a module has opened with `AllowExtraFor`.
**19 varieties fall outside it** (14 real components plus the 5 parse artefacts):

| Extra component | Varieties | Why the server refuses |
|---|---:|---|
| `SectorEvents` | 7 | not in `Extras` and not in the Heist lineage; reads nothing, so `AllowExtraFor("SectorEvents", <lineage>)` would open it |
| `DelveLight` | 5 | reads 10+ bytes; the server has no writer for it. These are Delve objects (a light, a darkness phase, the Abyss Lich boss, talisman flies, the cultist encounter object) |
| `/*StateMachine` | 3 | a parse artefact — should be dropped, not serialised |
| `/*DiesAfterTime` | 2 | a parse artefact — should be dropped, not serialised |
| `BeamController` | 1 | reads nothing; the Abyss cultist crystal |
| `Brackets` | 1 | reads nothing; the Heist illusionist (a rogue ally) |

Only the `SectorEvents` group needs a decision (it is a one-line `AllowExtraFor` per lineage, and the
component reads nothing). The two artefact groups need the parser fixed, not the server.
`DelveLight`, `BeamController` and `Brackets` are single varieties and can stay uncreatable.

### The whitelist the open list means

The client's own name for the whitelist is at `0x14196bd50`: *"wide-name whitelist callback: uses a
Monster override or entity name and invokes +0x50 on a match"*. The body looks the entity's monster
override up through `0x14013dd20` (a lookup in the type's name map at `+0x28`); when there is no override
it falls back to the entity's own name, compares it against a vector of wide strings, and on a match calls
the whitelisted object's `+0x10` slot. `0x141e6c410` (slot 10 of the Monster **type** vtable) is one such
`+0x50` target.

This is a **name** whitelist, not a component whitelist: it decides which entity names are treated
specially. It is not the enumeration the open list asks for. The enumeration is the component list above.

### What the client does with a `ControlZone` "projector"

The open list mentions "a ControlZone's projector". The `ControlZone` component reads nothing and carries
no projector of its own; the projection is done by the client's own code from the `.ot` block. No projector
component exists in the client's 213-name type table, and no `.ot` file under `Metadata/Monsters` declares
one. **Not-established** as a separate thing.

## Coverage

Read in this phase: the `Monster` component's registration (`0x1400689a0`), its class vtable
(`0x1435b33d8`, all 24 slots read), its type vtable (`0x1435b31a8`), its factory (`0x141e76390`) and
destructor (`0x141e76400`), its debug dump (`0x141e79900`), its member factory and destructor
(`0x141e7dcb0`, `0x141e7dc70`), the type's `@level` parser (`0x141e76860`), the slot-17 dispatch loop
(`0x141ec4a40`), the actor reader (`0x1421993f0`), the wide-name whitelist callback (`0x14196bd50`) and
its override lookup (`0x14013dd20`). Read from the client's own data: the merged component list of all
10,679 object types (`data/object-types.json`), the `MonsterVarieties` table (10,691 rows), the client's
213-name component type table (`Agents/docs/re/components.json`), and the slot 17 read sequences of every
component in `Agents/docs/protocol/schema.json`.

Not read in this phase: the `S→C 0x20` "monster types at a level" message (another phase's business), the
`Actor` component's own field semantics (phase 4's business), and the runtime behaviour of the `NPC`,
`ControlZone` and `SectorEvents` components on a live monster (needs the client running; the read
sequences above are the static reading of the same thing).

## Open

* The "346" figure in `10-chat-and-commands.md` §7 does not reproduce (see above). Either the definition
  behind it is not in the current data, or the number was taken from an earlier extraction. The open list
  should be re-worded to the measured numbers.
* The 7 `SectorEvents` varieties are the concrete gap: `AllowExtraFor("SectorEvents", <lineage>)` per
  module would open them, and the component reads nothing.
* The `/*` parse artefact affects 5 varieties and should be fixed in `scripts/re/ot_components.py`'s
  tokenizer (it strips `//` comments but not `/* … */` blocks). The client's own format reader
  `scripts/re/formats/objfile.py` already handles them.
* The monster component's own deserializer is the shared no-op, and the database's blank row is a
  consequence of the summary generator skipping bare-`ret` slot 17s. The generator's inclusion rule, not
  the client, is what needs looking at.
