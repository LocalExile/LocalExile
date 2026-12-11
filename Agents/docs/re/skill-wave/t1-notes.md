# t1 — passive-tree core, 0x1409c0000-0x1409e0000 (83 unnamed functions)

Ledger: `t1-naming.jsonl`, one line per function in `names_t1.tsv` order.

| state | count |
|---|---|
| candidate (named) | 34 |
| out-of-scope | 37 |
| not-established | 12 |

## What I read

- All 83 worklist entries: `re_db_decomp.py at` for signature/size/callers/callees plus the full
  decompiled body, callee names, string refs and address data refs pulled from `data/decomp.db`
  (`function`, `call`, `dataref`, `string_ref`, `vtable_slot`, `source_fts`) and resolved against
  `address_map` in `data/re.db`.
- Raw bytes and instructions with `scripts/re/dis.py` and a capstone/pefile pass over
  `Client/Game.exe` for every function I named with class `read-in-disassembler` (anchors carry the
  real first bytes and asm).
- `Agents/docs/re/rtti.json` (getters **and** vtables) to turn the 0x1431xxxxx data tables these
  functions install into `<lambda_N>` + owning `Class::Method` type strings.
- Neighbour context: the nearest named symbol before and after each worklist address, and the
  named neighbours of every callee.

## What I did not do

- No dynamic verification (no Frida/live client). Every statement is static.
- The console-panel cluster at 0x1409d3xxx-0x1409de66x was read statically only; I did not chase the
  out-of-range callers (0x140a0b050, 0x140a11860, 0x1409d6280) beyond their index names.
- I did not resolve the two console tab ids (42, 51) or the auto-named helpers
  (0x14170f190, 0x1416e1300, 0x140996970, 0x1409a8ab0, 0x1409a3560) — that is the main open thread.

## The finding: the passive tree UI is a graph of per-lambda delegate records

29 of the 83 functions are the constructors of a 2-word record `{table, receiver}`. Each such
function installs **its own table** at `0x143xxxxxx` and copies the captured receiver from
`[this+8]` (the 14-byte variants copy nothing). The table is a four-slot delegate ABI:

| slot | content |
|---|---|
| 0 | retaining copy-constructor of the record |
| 1 | stealing move-constructor (zeroes the source slot) |
| 2 | a per-lambda hook: identity for most, a real map lookup for `ApplyItemFromCharacterInventorySet` |
| 3 | `lea rax, [rip+X]; ret` — the `type_info` getter of the lambda closure type |

Slot 3 is the naming oracle. It returns the descriptor whose decorated name is
`.?AV<lambda_N>@?O@??RenderPassiveSkillNodes@PassiveSkillGraphView@InGame@Controls@UI@@...`, so the
owning `Class::Method` is a **type string**, not a guess (`read-in-build`, cited in each line).

Consequences worth carrying into the index:

1. **`RenderPassiveSkillNodes` is not one function.** It captures eleven lambdas
   (`<lambda_2>` … `<lambda_11>`, plus `<lambda_1>` in `ForEachNode`); each becomes its own record
   type with its own table. A per-node draw step that looks like "missing" code is probably one of
   these delegate records.
2. **The panel methods are instantiated per lambda too.** `PassiveSkillPanel_Console::PanelSwitchingFailed`
   alone owns four records (`<lambda_1>..<lambda_4>`), `SetClientInstanceSession` two,
   `GameCursorStateChanged` two, `ApplyItemToPassiveInternal` two, `CancelChanges` / `ApplyChanges` /
   `PlayMasteryOverrideEffect` / `NodeControl::Update` one each.
3. **Jewels are applied through a `std::function`.** The decorated name of the
   `ApplyItemToPassiveInternal` lambda carries
   `...AEBUPassiveSkillKey@Skills@@IV?$function@$$A6AXXZ@std@@`, i.e. the method takes a
   `std::function<void()>`: applying an item to a passive is finished asynchronously by a callback,
   not inline. `ApplyItemFromCharacterInventorySet` has no such parameter (plain `bool`, two
   `uint32`s, `bool`) but still builds a delegate record.
4. **Two different panels share record shapes.** The `ComboBox::SetSelectedByData<...>` records at
   0x1409ccc f0 / 0x1409ccd80 sit in the same idiom and are clearly not skill code — the idiom alone
   is not evidence of the passive tree, which is why I checked every table's slot 3.

## Other concrete findings

- **Connection-art hover box (0x1409de660).** Its only caller is the passive skill screen
  connection-art setter (0x1409dbf60). It derives a highlight box from the cached centre
  (+0x268/+0x26c) by subtracting 32x52 and adding 16x26, then stores `0x3e800000` = 0.25 at +0x490 —
  the connection-art hover is a fixed-offset box with a quarter-alpha fill, not a layout child.
- **Cursor-state handler (0x1409c9330).** Inside the `GameCursorStateChanged` cluster it resolves the
  hovered target through the owner's virtual at +0x378 and pushes `{retained handle, u16 selector,
  flag}` onto the panel's +0x18c8 vector — the same append helper the sibling handler uses, so the
  +0x18c8 vector is the cursor highlight list.
- **Ascendancy control carries its own lambda (0x1409c95d0, `<lambda_9_>` of the
  `PassiveSkillGraphControlAscendancy` ctor)** and the base `PassiveSkillGraphControl` carries
  `<lambda_7_>` of its ctor — the ascendancy tree and the normal tree are two controls built by the
  same ctor-with-delegates pattern.

## Contradictions / traps for the Lead

1. **`uses the PassiveJewelSlots table (N calls)` names are aggregation noise.** They are attached to
   arbitrary callers of table users: 0x141f15060 is named "uses the PassiveJewelSlots table (13 calls)"
   but is a passive-callback dispatcher reached from the console per-frame update. Do **not** accept
   those names (or "the cache getters of X + Y (N calls) helper") as scope evidence — I did not.
2. **The index's descriptive names are not class members.** Several named neighbours
   ("Constructs a UI element", "Fetches a caption", "Tests the tree ancestry") are shape-derived
   descriptions, so "a member of `PassiveSkill*`" cannot be inferred from adjacency to them.
3. Functions in this range that the index already named with long descriptions are mostly *not*
   passive-tree code either; the range boundary is a translation-unit boundary, not a feature
   boundary.

## Next steps

1. Resolve the console tab ids **42 and 51** compared at 0x143483d00 — that single mapping turns
   0x1409d5f20 (currently `not-established`) into the passive/ascendancy tab guard.
2. Name 0x14170f190 and 0x1416e1300 (tab resolution + tab id) and 0x140996970, 0x1409a8ab0,
   0x1409a3560; those five unlock 0x1409c8700, 0x1409c9450, 0x1409d38a0 and 0x1409da010.
3. Confirm the slot-2 semantics of the delegate ABI against a second module (e.g. the item or atlas
   panels): if slot 2 is "retarget/receiver set", the 291-byte map lookup at 0x1409c8dc0 wants a
   second look rather than a name.
