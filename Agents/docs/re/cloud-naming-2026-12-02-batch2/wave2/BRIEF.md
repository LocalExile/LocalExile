# Wave 2: naming the remaining unnamed small functions (2026-12-02)

You are one of three naming agents. Work only your own slice and write only your own ledger file.

- Slice 1 file: `wave2/queue-1.tsv`, ledger `wave2/names-d.jsonl`
- Slice 2 file: `wave2/queue-2.tsv`, ledger `wave2/names-e.jsonl`
- Slice 3 file: `wave2/queue-3.tsv`, ledger `wave2/names-f.jsonl`

The TSV is: `va  queue  row  size  lines  callers  callees  strings`. The slices are contiguous and
disjoint in address order; never name an address outside your slice.

## What a name must be

The project's rules, not suggestions:

1. A name says **what the function is or does**, never where it is. No `0x...` in a name.
2. At most 120 characters. No invented numbering (`(1)`, `handler_a`), no `sub_`/`unknown_`.
3. No hedging words: `probably`, `maybe`, `likely`, `unknown_`.
4. One meaning, one name. Copy an existing project name verbatim if the address already has one
   (then it is not a candidate; skip it).
5. Give the name the evidence supports. A role word plus the literal the function itself loads is
   the normal shape: `'channel_count' + LANGUAGE settings setter`, `'X' ActionType code pair
   registration`, `'on_open' handler-record setter`, `'Locators' component name getter`.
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
python -I -X utf8 scripts/re/naming/evidence.py <va> --lines 60
python -I -X utf8 scripts/re/re_db_decomp.py at <va>
python -I -X utf8 scripts/re/re_db_decomp.py src <va> | head -60
```

`evidence.py` prints size/lines, signature, the strings with the instruction site of each, callers
/callees by name, vtable slots, and the body head. Its `anchors` lines are real instructions:
`va  bytes  asm`. Use at least one for every `read-in-disassembler` name — preferably the instruction
that loads the literal the name quotes.

**Do not dump whole bodies.** Read at most 60 lines; decide the role from the head and the strings.
Most of this queue is small (<500 B), and a few lines already reveal the setter/registrar/getter
pattern. If the head is not enough, read one more short window and stop.

**If a literal looks truncated** (e.g. `ocal_player`), read the wide/ASCII bytes just before its VA
off the binary with `scripts/re/static/pe.py` and quote the full literal. Do not guess the prefix.

## Output: JSON Lines, one record per function

Candidate:

```json
{"va":"0x140dd01c0","name":"...","role":"helper","evidence_class":"read-in-disassembler","state":"candidate","strings":["PlayerInvited"],"anchors":[{"va":"0x140dd01c0","bytes":"48895c2418","asm":"mov qword ptr [rsp+0x18], rbx"}],"rationale":"...","missing":null}
```

Not established:

```json
{"va":"0x140012340","name":null,"role":"other","evidence_class":"not-established","state":"not-established","strings":[],"anchors":[],"rationale":"...","missing":"no literal, no named caller, and the field is read through an unknown virtual slot"}
```

**Write incrementally.** After every 10 records, append them to your ledger file immediately (open
with mode `a`, or keep the full list and rewrite after each batch of 10). Never keep everything in
memory to write once at the end — the previous wave lost a run that way.

Do not put an address-index row or a proposal file anywhere; the lead runs the ingest.

## Self-check before you report

```powershell
python -I -X utf8 scripts/re/naming/validate_ledger.py Agents/docs/re/cloud-naming-2026-12-02-batch2/wave2/names-d.jsonl
```

Fix every rejection. Then report: rows processed, candidate vs not-established counts, validation
result, and addresses you think the lead should look at.

## Volume and stopping

Process the **first 100 rows** of your slice first, then report. If quality holds and you want to
continue, keep going in address order, but always leave a valid, complete JSONL on disk. Stop after
your slice is done and report the final counts.

Never edit `Agents/docs/protocol/address-index.md`, `data/re.db`, `scripts/re/proposals.json`, or
another agent's files. The lead owns those.
