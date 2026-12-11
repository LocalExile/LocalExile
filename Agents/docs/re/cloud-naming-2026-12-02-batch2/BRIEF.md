# Batch 2: naming the remaining unnamed small functions (2026-12-02)

You are one of three naming agents. Work only your own slice and write only your own ledger file.

- Slice 1 file: `queue-1.tsv`, ledger `names-a.jsonl`
- Slice 2 file: `queue-2.tsv`, ledger `names-b.jsonl`
- Slice 3 file: `queue-3.tsv`, ledger `names-c.jsonl`

Each queue is a TSV: `va  size  lines  callers  callees  strings`. The slices are contiguous and
disjoint in address order; never name an address outside your slice.

## What a name must be

The project's rules, not suggestions:

1. A name says **what the function is or does**, never where it is. No `0x...` in a name.
2. At most 120 characters. No invented numbering (`(1)`, `handler_a`), no `sub_`/`unknown_`.
3. No hedging words: `probably`, `maybe`, `likely`, `unknown_`.
4. One meaning, one name. Copy an existing project name verbatim if the address already has one
   (then it is not a candidate; skip it).
5. Give the name the evidence supports. A role word plus the literal the function itself loads is
   the normal shape: `Deepwater crafting: 'OneCopy' recipe label builder`, `table row loader for
   'VillageJobs'`, `C→S 0x02ca 'Open Map' sender`.
6. If the evidence cannot tell you what it is, write a `not-established` record that says exactly
   what is missing. That is a valuable record, not a failure. Do not guess.

Roles: `helper`, `ctor`, `factory`, `handler`, `parser`, `loader`, `render`, `calculator`,
`writer`, `read`, `sender`, `dispatch`, `vtable-slot`, `thunk`, `class`, `other`.
Evidence classes: `read-in-disassembler` (you read instructions/strings; needs anchors),
`read-in-build` (client table/manifest names it; needs `source`), `inferred-from-caller` (only the
call site is known; needs anchor or source), `not-established`.

## How to get the evidence

Run from `F:\LocalExile-RE-Database`:

```powershell
python -I -X utf8 scripts/re/naming/evidence.py <va> --lines 80
python -I -X utf8 scripts/re/re_db_decomp.py at <va>
python -I -X utf8 scripts/re/re_db_decomp.py src <va> | head -80
```

`evidence.py` prints: size/lines, signature, the strings the function touches with the instruction
site of each, callers/callees by name, vtable slots, and the body head. Its `anchors` lines are
real instructions: `va  bytes  asm`. Use at least one of them for every
`read-in-disassembler` name — preferably the instruction that loads the literal the name quotes.

Read the body. Decide the role from what it does (writes a message, builds a widget, loads a row,
computes a value, forwards a call, handles a click). Then name it with the subject from the
strongest evidence: a literal string, a `ClientStrings` control, a table/asset name, a vtable slot,
or a caller that already has a name. The literal often identifies the subject; the body tells the
role.

## Output: JSON Lines, one record per function

Candidate:

```json
{"va":"0x14000ae70","name":"Deepwater crafting: builds the four 'Copies' recipe captions","role":"helper","evidence_class":"read-in-disassembler","state":"candidate","strings":["DeepwaterCraftingOneCopy"],"anchors":[{"va":"0x14000ae70","bytes":"48895c2418","asm":"mov qword ptr [rsp+0x18], rbx"}],"rationale":"loads DeepwaterCraftingOne/Two/Three/FourCopies and passes each to the ClientStrings getter","missing":null}
```

Not established:

```json
{"va":"0x140012340","name":null,"role":"other","evidence_class":"not-established","state":"not-established","strings":[],"anchors":[],"rationale":"body reads a field and returns it","missing":"no literal, no caller with a name, and the field is read through an unknown virtual slot"}
```

Do not put an `address index` row or a proposal file anywhere; the lead runs the ingest.

## Self-check before you report

```powershell
python -I -X utf8 scripts/re/naming/validate_ledger.py Agents/docs/re/cloud-naming-2026-12-02-batch2/names-a.jsonl
```

Fix every rejection it reports. Then report: good/rejected counts, how many candidates vs
not-established, and any address you think the lead should look at.

## Volume and stopping

First wave: **process the first 150 rows of your queue** (or all of them if fewer). Quality beats
volume: 100 solid names are worth more than 300 guesses. When you finish 150, report and stop; the
lead will send the next chunk.

Never edit `Agents/docs/protocol/address-index.md`, `data/re.db`, `scripts/re/proposals.json`, or
another agent's files. The lead owns those.
