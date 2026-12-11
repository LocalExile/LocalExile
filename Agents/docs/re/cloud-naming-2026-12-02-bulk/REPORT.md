# Small-function naming, wave 5 (2026-12-02): the unreachable bulk

The last band: the functions of 128 bytes or less that **nothing calls**. The lead's wave.

## What this band is

After wave 4 named everything under 128 bytes that some evidence could still identify, 141,590
functions were still unnamed. The measurement that shaped the wave:

| | count |
|---|---|
| unnamed, 0-128 B | 141,590 |
| with no caller at all | 139,974 (99%) |
| with a literal | 0 (already named in wave 4) |
| in a virtual table | 0 (already named in wave 4) |
| calling at least one already-named function | 110,108 (78%) |

These are template instantiations the compiler emitted and nothing uses, and the destructors and
reference-drop helpers a class emits for its own members. 99% of them are unreachable.

## How they are named

A function whose dominant callee destroys a wide string destroys a wide string. So the name is the
callee's name -- **the project's own name for that meaning, taken verbatim**, so one meaning keeps
one name across the whole index rather than growing a second spelling for it.

A family is the callee's description with its `thunk to ` / `forwards to ` prefixes removed and its
explanation after the colon dropped, so "thunk to wide string destructor: frees the heap buffer ..."
and "wide string destructor: frees the heap buffer ..." are one family. Within a family the
canonical name is the one without an explanation, and the most common one when there is none.

Where the index already carried two spellings of one meaning, the bulk uses the one the project
prefers: `Destroys the wide string` rather than `wide string destructor: ...`, `Frees memory` rather
than `free: finds the heap that owns the block ...`, `Registers an atexit handler` rather than
`atexit registration helper`. That is what `canonical` in `lead_bulk_batch.py` records.

## Results

| | |
|---|---|
| records | 139,970 |
| candidates (named) | 109,255 |
| not-established | 30,715 |
| distinct names | 3,133 |
| evidence class | every candidate is `inferred-from-caller` |

The families that carry the band:

| addresses | name |
|---|---|
| 20,916 | `Destroys the wide string` |
| 12,909 | `drop an intrusive reference and clear the leading pointer field` |
| 8,682 | `drop an intrusive reference and clear the secondary pointer field` |
| 8,577 | `Destroys the narrow string` |
| 6,059 | `Frees memory` |
| 6,014 | `UI asset handle destructor: restores its vtable and releases the optional asset entry at +8` |
| 3,106 | `releases the reference held by the pointer at +0x8, tearing the object down when both counts reach zero` |
| 3,006 | `stat calculator registration` |
| 2,549 | `Action dispatcher helper` |

**30,715 records are not-established**: every function they call is still unnamed, and with no
caller, no literal and no virtual slot there is nothing left to name them by. They are recorded
with that reason spelled out, which is the useful answer: the next person does not repeat the
search, and the count says exactly how much of the client the evidence cannot reach.

## Coverage after this wave

| function size | functions with a body | named | share |
|---|---|---|---|
| **0-128 B** | **164,479** | **132,154** | **80.3%** |
| 128-512 B | 42,540 | 34,359 | 80.8% |
| 512-2048 B | 21,778 | 18,668 | 85.7% |
| 2048-8192 B | 2,815 | 2,807 | 99.7% |
| 8192 B and up | 205 | 205 | 100% |
| **total** | **231,817** | **188,193** | **81.2%** |

The index carries **187,541 named rows** and the database **189,233 named addresses**; the small
difference is the handful of addresses that carry a name for a build other than 3.29.3c.

**43,624 functions are still unnamed.** What is left is what the evidence cannot reach:

| | count |
|---|---|
| 0-128 B, every callee unnamed | 32,325 |
| 128-512 B, no literal, no named neighbour | 8,181 |
| 512-2048 B, no literal and only generic runtime callees | 3,110 |
| 2048 B and up | 8 |

Those are the honest remainder: functions whose every caller and callee is unnamed and which carry
no literal of their own. The index says so for each of them, and that is the answer a reader can
act on -- the search has been done.

## The gate caught a collision

One name in this wave was named after its caller -- "player Inventories component helper" -- and that
made it answer the golden question "Which function reads the player's Inventories component?" just as
well as the reader does. The golden set is the knowledge base's own query, so the name was wrong
twice over: it answered a question it should not answer, and it did not say what the function is.

It is now `Destructor: releases the reference-counted members at +0x58 and +0x70`, which is what the
body does. The gate is the point of the golden set, and this is what it is for.

## Reproduce / verify

```powershell
cd F:\LocalExile-RE-Database
python -I -X utf8 scripts/re/naming/validate_ledger.py Agents/docs/re/cloud-naming-2026-12-02-bulk/names.jsonl
python -I -X utf8 scripts/re/naming/audit_index.py
python -I scripts/re/re_db.py build && python -I scripts/re/re_db.py check && python -I scripts/re/re_db.py golden
```
