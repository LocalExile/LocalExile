# Boss wave 2026-12-03 — phase 0 and phase 3: the monster component's deserializer and the varieties with other components

Working notes for the two phases. The finding itself is in
[`Agents/docs/re/monster-components.md`](../../monster-components.md); this file is the scratch behind it.

Binary read: `F:\LocalExile-RE-Database\Client\Game.patched.exe`, sha256
`f98b0d4dbdb4a7a19859fa210eea4012e6ed5a7e7046fed94db3e7ecc947c060` (the 3.29.3c release; its `.text` is
byte-identical to `Client/Game.exe`, whose whole-file hash is the release's).

Commands were run from `F:\LocalExile-RE-Database`; the server's files from `F:\local exile`.

## Phase 0 — the hole in `component.monster.1400689a0`

### What the database says

```
$ python -I -X utf8 scripts/re/re_db.py query \
    "select id, class_symbol, pool_symbol, factory_symbol, vtable_symbol, deserializer_symbol, slot17, slot20, read_sequence from component where id='component.monster.1400689a0'"

component.monster.1400689a0 | monsters-10.monster-component-slot-17-ret | data.1445c70b0
  | applied-proposals-1165-names.static-initializer-registers-the-named-allocator-monster-with-its-own-vtable
  | vt.1435ab250 | (no deserializer) | 5369696640 | 5369696640 | (no read sequence)
```

`5369696640` is `0x1400f1180` — the shared empty `ret`.

### What the client says

The component's class vtable is `0x1435b33d8` (installed by the factory `0x141e76390`). Its slots:

```
slot0  +0x00 = 0x1415d6e70      slot12 +0x60 = 0x141e27520
slot1  +0x08 = 0x141e78c40      slot13 +0x68 = 0x1400f1180
slot2..9    = 0x1400f1180      slot14 +0x70 = 0x1400f1180
slot10 +0x50 = 0x1400ecff0      slot15 +0x78 = 0x1400f1180
slot11 +0x58 = 0x141e79900      slot16 +0x80 = 0x1415d6ea0
                              slot17 +0x88 = 0x1400f1180   <- the deserializer
                              slot18 +0x90 = 0x1400f1180
                              slot19 +0x98 = 0x1415d6eb0
                              slot20 +0xa0 = 0x1400f1180
                              slot21 +0xa8 = 0x1400f1180
                              slot22 +0xb0 = 0x141e7dc70
                              slot23 +0xb8 = 0x141e7dcb0
```

`0x1400f1180` is `c2 00 00` — `ret`. One RIP-relative reference to `0x1435b33d8` in all of `.text`:

```
0x141e763be  48 8d 0d 13 d0 73 01   lea rcx, [rip+0x173d013]   ; 0x1435b33d8
```

`0x141ec4a40` is the slot-17 dispatch loop:

```
(**(code **)(*plVar2 + 0x88))(plVar2, param_4);   // +0x88 = slot 17, with the reader
```

so the client calls the `Monster` component's slot 17 when it reads a monster's blob — and that call
returns immediately.

### The factory

```
$ python -I -X utf8 scripts/re/re_db_decomp.py src 0x141e76390

plVar1 = FUN_141e49dd0(0x1445c70b0,0x20);
plVar1[1] = param_2;
*(undefined1 *)(plVar1 + 2) = 0;
*plVar1 = (longlong)&PTR_FUN_1435b33d8;
plVar1[3] = param_1;
if (*(int *)(param_1 + 0x20) == 0) {
  FUN_1400ec770(alStack_28,"Creating monster with no level");
  FUN_142ce6a40(alStack_28,&DAT_143a5b6b8);
}
```

The component holds the owner at `+0x08` and the monster type at `+0x18`; the level is the type's `+0x20`.

### The level's route

The type path is `"<variety Id>@<level>"`. The type's own vtable `0x1435b31a8` has slot 9
(`+0x48`) = `0x141e76860`, whose body scans the wide string for `'@'` (`0x40`).

### Why the row is blank

`scripts/re/re_db_build.py` (`load_components`) fills `deserializer_symbol` / `read_sequence` by matching
the component's primary vtable against `summaries["components"]` in
`Agents/docs/protocol/schema.json`. The schema generator only emits a summary for a vtable whose slot 17
is code — a bare `ret` reads nothing and is omitted (schema.md says so explicitly: *"Slot 17 is what
`0x141ec4a40` calls; a slot 17 that is a bare `ret` reads nothing and is omitted"*). So the blank row is
the generator's inclusion rule, not a missing reader.

Checked across all 234 component rows: 147 primary vtables have no schema summary; 76 of those have a
bare-`ret` slot 17, 37 have no slot 17 at all, and 34 have code (those are mostly the `Global`
registration's many vtables, which are not components).

### The comparison the brief asked for

`component.clientactor.140039540` and `component.clientinternalactor.140089dd0` share the reader
`0x1421993f0` (the index name `objects-and-components.comp9.2`), whose read sequence is:

```
u32 | if … { bytes[var] } | u16 | u8 | if … { u8 → +0x230 | u8 | goto } | u32 | u32 → +0x274 | vcall [vt+0xa0](reader arg 1)
```

That is the **Actor** component, not the Monster one. The monster component reads nothing, so "which
field differs" has no field answer.

## Phase 3 — the varieties with other components

### Data

* `data/object-types.json` — the merged component list of 10,679 object types (the server's copy of the
  client's own model).
* The `MonsterVarieties` client table — 10,691 rows.
* `Agents/docs/re/components.json` — the client's 213-name component type table (`0x142fe6f10`, read
  through `0x14247b130`).
* `Agents/docs/protocol/schema.json` — the slot 17 read sequences.

### The 346

Not reproducible. Every definition tried is in `monster-components.md`; the subset search over all 21
non-base components found no combination giving 346, for either the own list or the chain, for either
varieties or distinct types.

### The parse artefacts

`/*StateMachine` and `/*DiesAfterTime` are not components:

* not in the client's 213-name type table — a merged list of 10,679 types contains exactly these two names
  outside it and nothing else;
* they come from `/* … */` block comments. `Metadata/Monsters/LeagueAzmeri/FallenGods/FallenSplit` opens
  a comment at `/*StateMachine` and closes it at `}*/` after its `Transitionable` block; its `client`
  block opens a second comment the same way. `Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBossStalkerOrb`
  does the same with `/*DiesAfterTime`.
* `scripts/re/ot_components.py`'s `TOKEN` (line 285) is
  `r'"[^"]*"|\'[^\']*\'|[{}=]|[^\s{}=]+'` and the text is only stripped of `//` comments (line 439), so
  the comment's opening text becomes a section name. The project's format reader
  `scripts/re/formats/objfile.py` (whose tokenizer has `/\*.*?\*/` in its whitespace group, and whose
  header names `0x14247c6a0` as the client's reader) sees no top-level section in either file.

### The server's gap

`MonsterObject.CanSerialize` accepts the base eleven plus `Extras` plus `ControlZone` plus whatever
`AllowExtraFor` opened. `Modules/Core/Game/GameModule.cs:86` opens
`AllowExtraFor("SectorEvents", "Metadata/Monsters/LeagueHeist/NPCAllies/NPCAlliesBase")`, so the three Heist
rogue allies are creatable and the other seven `SectorEvents` varieties are not.

### The whitelist

`0x14196bd50` — the index's *"wide-name whitelist callback: uses a Monster override or entity name and
invokes +0x50 on a match"*. It is a name whitelist, not a component whitelist: it looks the entity's
monster override up through `0x14013dd20` (the type's name map at `+0x28`), falls back to the entity's
own name, and on a match calls the whitelisted object's `+0x10` slot. `0x141e6c410` (slot 10 of the
Monster **type** vtable `0x1435b31a8`) is one such target.

## Names

`names.jsonl` holds five proposals, all validated by `scripts/re/re_db_ingest.py` (report:
`ingest-report.md` — 5 kept, 0 rejected, 3 ready to attach, 2 waiting for their index row):

| address | name |
|---|---|
| `0x1400ecff0` | component default slot 10: returns zero |
| `0x1400ed720` | component default slot 9: returns false |
| `0x1415d6e70` | component base destructor: installs the base vtable and frees |
| `0x1415d6ea0` | component base forwarder to the object's slot 15 |
| `0x1415d6eb0` | component base forwarder to the object's slot 18 |

All five are the shared stubs of the Monster component's vtable (`0x1435b33d8`) and were unnamed before
this phase; none of them is monster-specific — the point of naming them is that the Monster component's
vtable is built almost entirely out of shared defaults, which is the Phase 0 finding in the vtable's own
terms.

**Addresses in this area that were already named** (a concurrent naming wave covered them, so no proposal
is filed): `0x1400689a0` (*static initializer: registers the named allocator 'Monster' …*),
`0x141e76390` (*its factory ("Creating monster with no level")*), `0x141e76860` (*Monster component type;
slot 9 parses the `@level` suffix*), `0x141e79900` (*'Level:' raises a C++ exception* — the body is in
fact the Monster component's info dump, which prints `Monster Type: `, `Monster Variety: `, `Parent OT: `,
`Level: ` and `Granted Effects: `), `0x141e7dcb0` (*0x368-byte factory: install interfaces, initialize
+0xc8 …* — the body builds an `ObjectMagicProperties` object, pool `0x1445c7010`, vtable `0x1435b3740`),
`0x141e7dc70` (*Frees memory*), `0x141e78c40` (*Looks the component up by interned key*),
`0x141e6c410`, `0x141e76400`, `0x141e76430`, `0x141e76530`, `0x141e49dd0`, `0x141e49cc0`.

Two of those existing names are **misleading** and the Lead may want to replace them by hand:

* `0x141e79900` is named after one of the strings it prints; it is the Monster component's slot-11 info
  dump (it also raises the `m_GrantedEffects` index exception, so the existing name is not wrong, only
  incomplete).
* `0x141e7dcb0` is a generic "0x368-byte factory" name; the body installs the `ObjectMagicProperties`
  vtable `0x1435b3740`, so the name hides which component it builds.

## Files

* `notes.md` — this file.
* `non-monster-components.json` — the per-component table (varieties, types, client reader, read
  sequence, server support).
* `variety-extra-components.json` — the varieties by the extra component they carry.
* `own-file-extra-blocks.json` — the `.ot` files under `Metadata/Monsters` whose own top-level blocks
  include a non-standard component.
* `names.jsonl` — the proposed names (the Lead publishes them).
* `ingest-report.md` — the ingest tool's verdict on `names.jsonl`.
* `run.json` — the binary identity the ledger claims names for.

## Not touched

`Agents/docs/protocol/address-index.md`, `scripts/re/proposals.json`, `data/re.db`,
`Agents/docs/protocol/14-monster-packs.md`, `Agents/docs/protocol/12-quests.md`,
`Agents/docs/protocol/10-chat-and-commands.md`, `Agents/docs/protocol/11-skills.md` and the other phases'
directories were **not** modified.
