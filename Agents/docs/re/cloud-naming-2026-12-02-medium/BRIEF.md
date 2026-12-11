# Medium-function naming batch (2026-12-02): 0.5-2 KB, four parallel agents

You are one of four naming agents. Work only your own slice and write only your own ledger file.

- Slice 1: `queue-1.tsv`, ledger `names-a.jsonl`
- Slice 2: `queue-2.tsv`, ledger `names-b.jsonl`
- Slice 3: `queue-3.tsv`, ledger `names-c.jsonl`
- Slice 4: `queue-4.tsv`, ledger `names-d.jsonl`

Each queue is a TSV: `va  size  lines  callers  callees  strings`. The four slices are contiguous,
disjoint address ranges (513-2047 bytes per function). Never name an address outside your slice,
and never touch another agent's ledger. A different, concurrent campaign
(`Agents/docs/re/cloud-naming-2026-12-02-batch2/`) is naming functions of 512 bytes or less: stay
out of that directory entirely.

## What a name must be

The project's rules, not suggestions:

1. A name says **what the function is or does**, never where it is. No `0x...` in a name.
2. At most 120 characters. No invented numbering (`(1)`, `handler_a`), no `sub_`/`unknown_`.
3. No hedging words: `probably`, `maybe`, `likely`, `unknown_`.
4. One meaning, one name. If the address already has a project name, it is not a candidate; skip it.
5. Give the name the evidence supports. Role word plus the literal the function itself loads is the
   normal shape, e.g.
   - `ShieldTypes table loader: reads 20-byte rows into a vector and a qword-keyed map`
   - `Actor animation event handler: event 0xbbd2 (remove_collidability) clears Positioned blocking (+0x1e5 & 8)`
   - `Crafting filter button ctor: binds the FilterButtons default path and creates the FilterLine image child`
   - `C→S 0x02ca 'Open Map' sender`
6. If the evidence cannot tell you what it is, write a `not-established` record saying exactly what
   is missing. That is a valuable record, not a failure. Do not guess. A body that is only a
   wrapper/thunk around an unnamed callee is `not-established`, not a guess.

Roles: `helper`, `ctor`, `factory`, `handler`, `parser`, `loader`, `render`, `calculator`,
`writer`, `read`, `sender`, `dispatch`, `vtable-slot`, `thunk`, `class`, `other`.
Evidence classes: `read-in-disassembler` (you read instructions/strings; needs anchors),
`read-in-build` (a client table/manifest names it; needs `source`), `inferred-from-caller`
(only the call site is known; needs anchor or source), `not-established`.

## How to get the evidence

Run from `F:\LocalExile-RE-Database` (that is where the tools and `data/` live; the client is
`Client/Game.patched.exe`):

```powershell
python -I -X utf8 scripts/re/naming/evidence.py <va> --lines 120
python -I -X utf8 scripts/re/re_db_decomp.py at   <va>     # signature, size, lines, dup body
python -I -X utf8 scripts/re/re_db_decomp.py src  <va>     # the whole decompiled body
python -I -X utf8 scripts/re/re_db_decomp.py callers <va>  # direct callers
python -I -X utf8 scripts/re/re_db_decomp.py strings "<literal>"   # who else uses a literal
```

`evidence.py` prints the size/lines, signature, every string the function touches with the
instruction site of each, callers/callees by name, vtable slots, and the head of the body. Its
`anchors:` lines are real instructions: `va  bytes  asm`. Use at least one of them for every
`read-in-disassembler` name, preferably the instruction that loads the literal the name quotes.

Read the body. Decide the role from what it does (writes a message, builds a widget, loads a table
row, computes a value, forwards a call, handles an event). Then name it with the subject from the
strongest evidence: a literal string, a `ClientStrings` control name, a table/asset name, a vtable
slot, or a caller that already has a name. The literal usually identifies the subject; the body
tells the role.

Two traps: strings are often **UTF-16** and a reference can land in the middle of a literal, so
find the string head before quoting it. And a body inside the bundled libraries (`exprtk`,
`curl`, `spirv`, `D3D`/`VK_`/`DXGI`) is a library function, not game logic: name it as such
(`exprtk: ...`) or mark it `not-established`; do not dress it up as gameplay.

## Output: JSON Lines, one record per function

Candidate:

```json
{"va":"0x14000ae70","name":"Deepwater crafting: builds the four 'Copies' recipe captions","role":"helper","evidence_class":"read-in-disassembler","state":"candidate","strings":["DeepwaterCraftingOneCopy"],"anchors":[{"va":"0x14000ae70","bytes":"48895c2418","asm":"mov qword ptr [rsp+0x18], rbx"}],"rationale":"loads DeepwaterCraftingOne/Two/Three/FourCopies and passes each to the ClientStrings getter","missing":null}
```

Not established:

```json
{"va":"0x140012340","name":null,"role":"other","evidence_class":"not-established","state":"not-established","strings":[],"anchors":[],"rationale":"body reads a field, calls one unnamed helper and returns it","missing":"no literal, no caller with a name, and the field comes through an unknown virtual slot"}
```

Also put the mechanism in `check` when you have one sentence for it (the ingest copies `check`
into the proposal's `method`): what the body actually does, not a restatement of the name.

**Write incrementally**: append every 5 records, never hold 50 in your head. Do not write an
address-index row, a proposal file, or anything outside your own ledger.

## Self-check before you report

```powershell
cd "F:\local exile"
python -I -X utf8 "F:\LocalExile-RE-Database\scripts\re\naming\validate_ledger.py" "Agents/docs/re/cloud-naming-2026-12-02-medium/names-a.jsonl"
```

It checks names, roles, evidence classes, anchor bytes against the real PE, and refuses renaming.
Fix every rejection it reports, then report: good/rejected counts, candidates vs not-established,
and any address you think the lead should look at (a duplicate family, a name that contradicts the
body, a function worth escalating to a study).

## Volume and stopping

Process **all 50 rows of your slice**. Quality beats volume: 35 solid names and 15 honest
`not-established` records are better than 50 guesses. When your slice is done, validate, report,
and stop; the lead runs the ingest into the database.

## Files you must not edit

`Agents/docs/protocol/address-index.md`, `Agents/docs/re/cloud-naming-2026-12-02-batch2/**`,
`data/re.db`, `data/decomp.db`, `scripts/re/proposals.json`, `Client/**`, and any other agent's
ledger. Your only writes are your own `names-*.jsonl`.

---

# Phase 2 (same day): the rest of the band, plus the last 2-4 KB functions

Phase 1 (queues 1-11, ledger `names.jsonl`, 480 records) is already in the address index and the
database. Phase 2 continues on the same rules, with two changes:

- **Queues 12-15**: the remaining unnamed 0.5-2 KB functions that carry at least one nameable
  literal (the pool after phase 1's slices and after identical bodies were deduplicated).
- **Queues 20-23**: the last unnamed 2-4 KB functions (97 in the whole client; the band is otherwise
  94.8% named). They are larger than the phase-1 band: read the whole body before you name one.
- One ledger per agent for both slices (`names-l` … `names-o`), same JSON Lines schema, same validator.
- Where the `strings` column is empty, the evidence is the body plus callers/callees: read the full
  decompiled body (`re_db_decomp.py src <va>`) and name only what the body actually does. A forwarder
  into an unnamed callee is `not-established`, not a guess.

Never re-name an address that phase 1 already named or another queue already lists; the validator
refuses it and the ingest would too.
