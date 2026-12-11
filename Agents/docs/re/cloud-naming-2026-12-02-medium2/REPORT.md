# Medium and large function naming (2026-12-02): 16,524 records, 13,406 names

The functions of 512 bytes and more that carried no name. The small-function band was worked by
naming agents in parallel; this band was the lead's.

## The queue

`make_medium_queue.py` built the queue from `data/decomp.db`: every root function with a body, of
512 bytes or more, not named in the database. Each row carries the evidence a reader can use --
the literals the function loads, the already-named functions it calls and that call it, whether it
is a virtual slot, whether it reads a client table -- and the 16,527 rows were split into 42
contiguous, disjoint files.

## What the evidence actually supports

For each function the subject is, in order of strength:

1. **a literal the function itself loads** -- the literal says what the function is about;
2. **an already-named callee that carries a subject** -- "SoundEffects.dat name lookup" means the
   caller plays a sound, "uses the Notifications table" means it handles a notification;
3. **a bundled library the function belongs to** -- the library prefix names it, and the literal or
   the callee gives the rest;
4. **the body shape** -- the role only.

Two devices did the heavy lifting:

**Literal-set and callee-set family matching** (`family_match.py`). A function that loads exactly
the same literals as an already-named function does the same thing, and one meaning carries one
name, so those functions take the family's name verbatim. **810 records** were named this way, from
113 distinct family names -- 325 by literal set, 485 by callee set.

**Subsystem prefixes.** The client ships **Vulkan and D3D12 side by side**, in parallel address
regions, and the index already names code around them ("Vulkan instance factory: filters advertised
extensions...", "Vulkan device initializer: selects queues and extensions..."). A function in those
regions is named with its backend's prefix. The region is only trusted when it really holds that
backend: a cluster of named functions, not a single scattered mention of the word. An earlier
version of this pass trusted any mention within 192 KB and mis-tagged **1,050** functions -- a
startup-argument parser came out as `Vulkan: '--login-port' raises the invalid-parameter failure`.

## Results

| | |
|---|---|
| records | 16,524 |
| candidates (named) | 13,406 |
| not-established | 3,118 |
| anchors | 13,406, every one read at its VA in `Client/Game.patched.exe` |
| distinct names | 1,942 -- the rest are families that share one name |
| longest name | 120 characters |

Evidence classes: `read-in-disassembler` 3,634 (the subject came from the function's own bytes),
`inferred-from-caller` 9,772 (the subject came from a callee that already carries a name),
`not-established` 3,118.

Library and region prefixes: `MSVC STL` 478, `Shader` 347, `OpenSSL` 130, `D3D12` 108,
`Vulkan` 106, `Crypto++` 99, `exprtk` 55, `curl` 39.

## The 3,118 not-established records

**3,103 of them carry no literal at all**, and every function they call is unnamed or is generic
runtime code. They are the renderer's internal helpers, the container's template members, and the
client's own utility code that says nothing about itself. Recording them as `not-established` with
the reason spelled out is the honest answer, and it is the useful one: the next person does not
repeat the search. The remaining 15 carry a literal that does not identify them either.

The rule the pass follows: **a name is only written when the evidence supports it.** A guess that
reads well is still a guess, and it would be indistinguishable from a fact later.

## Band coverage

| function size | functions | named | share |
|---|---|---|---|
| 0-128 B | 164,479 | 7,285 | 4.4% |
| 128-512 B | 42,540 | 34,358 | 80.8% (raised by the wave-3 small-function batch) |
| **512-2048 B** | **21,778** | **18,668** | **85.7%** (was 24.8% before this run) |
| 2048-8192 B | 2,815 | 2,807 | 99.7% |
| 8192 B and up | 205 | 205 | 100% |

The medium and large bands are now essentially exhausted: **8 unnamed functions** remain above
2 KB, and 3,110 in the 512-2048 B band -- all of them in the not-established set.

The next band is the small one: 157,194 functions of 128 bytes or less are still unnamed, and **94%
of them have no caller at all** -- template instantiations nothing uses and compiler-generated
helpers reachable only through a vtable or a runtime registry. The wave-3 small-function batch
(`cloud-naming-2026-12-02-small3`) took the 128-512 B band from 56.2% to 80.8%; what it says about
the band below it is in that batch's report.

## How it reached the database

1. `re_db_ingest.py --write`: 16,525 records kept, 0 rejected, 0 copies of index names.
2. `append_index.py`: 13,407 rows appended under "Names from the 2026-12-02 medium and large
   function run".
3. `re_db.py build` -> `check`: **the database agrees with its sources**.
4. `promote_pending.py`: the waiting proposals attached to their rebuilt symbol ids.

One address, `0x1414a1b80`, sat in both this band and the small-function band (they meet at 512
bytes). The small-function slice named it from the body it read; that name is the better one, so
the address was handed over to that batch (`handover_overlap.py`).

## Two things the tooling had to be taught

**A name cannot contain a pipe.** An address-index row is `| address | kind | name |`, and the
database parses it by splitting the row on `|`. Seven names carried a literal with a pipe in it --
`'root|main_barrel'`, `'PassiveAllocation::IsAllocatedLeaf | Failed to find node from ID'` -- and
the database stored a name the index did not carry, which the gate correctly refused. They were
rewritten to say the same thing without the pipe (`fix_pipe_names.py`).

**A proposal's evidence must point at the ledger the record came from.** The ingest's default
evidence path is the 2026-11-27 ledger, so a run that does not pass `--evidence` writes proposals
that point at a file that does not contain them. The first ingest of this batch did that, and it was
re-run with the right path.

## Reproduce / verify

```powershell
cd F:\LocalExile-RE-Database
python -I -X utf8 scripts/re/naming/validate_ledger.py Agents/docs/re/cloud-naming-2026-12-02-medium2/names.jsonl
python -I -X utf8 scripts/re/naming/band_coverage.py 512 99999999
python -I -X utf8 scripts/re/naming/family_match.py --band 512 99999999 --report families.tsv
python -I scripts/re/re_db.py build && python -I scripts/re/re_db.py check && python -I scripts/re/re_db.py golden
```
