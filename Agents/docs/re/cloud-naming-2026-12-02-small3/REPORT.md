# Small-function naming, wave 3 (2026-12-02): 18,640 records, 10,458 names

The functions of 128 to 511 bytes that no earlier batch reached. The lead's wave.

## The queue

`make_medium_queue.py --low 128 --high 512 --any-literal` built the queue from `data/decomp.db`:
every root function with a body, in that size band, not named in the database. **18,640** rows, split
into 47 contiguous, disjoint files of 400.

The `--any-literal` flag matters: the earlier queue only kept literals that *looked like a name*, and
in this band that filter rejected everything -- 0 of the 18,627 candidates carried a "nameable"
literal, while 1,161 carried some literal at all. Which literal can carry a subject is the reader's
judgement, not the queue's.

## What the evidence supports

The same three devices as the medium band, with one addition:

1. **a literal the function itself loads** -- the subject;
2. **an already-named callee** -- its description is the subject;
3. **a bundled library or renderer backend** -- the prefix is the subject;
4. **the body shape** -- the role only.

**The needle map.** A published name says what a function does -- "Allocates aligned memory" -- and
that replaces the description it was named from ("aligned allocation"). A later pass that finds that
function as a callee has lost the description it needed. `needle_map.py` reads the published ledgers
and recovers the description each name was built from, keyed by address, so the description stays
usable as evidence for the next wave. 10,193 of the 13,406 medium-band names carry one.

**Call dominance.** The role comes from the callee the function *leans on* -- the one it calls most.
A function that frees twice and allocates once is not named "allocates memory". A generic role
("destroys the wide string") is only used when that callee accounts for at least 40% of the calls, or
when the body is short. On a big function that merely calls it, the role would say less than the
body does.

## Results

| | |
|---|---|
| records | 18,640 |
| candidates (named) | 10,458 |
| not-established | 8,182 |
| anchors | 10,458, every one read at its VA in `Client/Game.patched.exe` |
| distinct names | 1,353 -- the rest are families that share one name |
| longest name | 120 characters |

Evidence classes: `inferred-from-caller` 7,764 (the subject came from a callee that already carries
a name), `read-in-disassembler` 2,694 (the subject came from the function's own bytes),
`not-established` 8,182.

Prefixes: `Shader` 593, `MSVC STL` 135, `Vulkan` 105, `D3D12` 71, `OpenSSL` 44, `Crypto++` 40,
`curl` 24, `DXGI` 15.

## The 8,182 not-established records

**8,159 of them carry no literal at all**, and every function they call is unnamed or is generic
runtime code. The other 23 carry a literal that does not identify them. This is the honest answer,
and it is the useful one: the next person does not repeat the search.

The band is now **80.8% named** (was 56.2% before this wave; 23,895 of 42,540).

## Band coverage after this wave

| function size | functions | named | share |
|---|---|---|---|
| 0-128 B | 164,479 | 7,285 | 4.4% |
| **128-512 B** | **42,540** | **34,358** | **80.8%** |
| 512-2048 B | 21,778 | 18,668 | 85.7% |
| 2048-8192 B | 2,815 | 2,807 | 99.7% |
| 8192 B and up | 205 | 205 | 100% |

**168,494 functions are still unnamed, and 157,194 of them are 128 bytes or less.**

## What is left in the smallest band, and why it is different

| | count |
|---|---|
| unnamed, 0-128 B | 157,194 |
| with no caller at all | 147,623 (94%) |
| with a caller | 9,571 |
| in a vtable | 4,712 |
| with a literal | 3,295 |
| with a body of 20 lines or less | 89,004 |

**94% of that band has no caller.** These are template instantiations the compiler emitted and
nothing uses, compiler-generated helpers referenced only from a vtable or a runtime registry, and
the bulk of the MSVC standard library and C runtime. Naming 147,000 functions that nothing reaches
would add rows without adding knowledge: the useful subset is the ~10,000 that are reachable, plus
the ~4,700 whose identity is their virtual slot.

So the next wave is not "name everything under 128 bytes". It is:

1. the ~9,600 functions of that band that **have a caller** -- the same evidence chain as this wave;
2. the ~4,700 that are **virtual slots** -- a slot's identity is what it overrides, and the index
   already names 23,809 slots;
3. the remaining unreachable bulk **by family**, as the MSVC library names the medium band now does
   (`MSVC STL: ...`), rather than one row per instantiation.

That last point is a judgement call the maintainer should make: a hundred rows that say
`MSVC STL: vector growth` carry more than a hundred rows that each say the same thing but point at a
different address.

## Two things the tooling had to be taught

**A name cannot carry a pipe.** An index row is `| address | kind | name |`, and the database parses
it by splitting the row on `|`. Two names in this batch quoted a literal with a pipe in it -- the
printable-ASCII character set, and `'Expected number or min|max in argument'` -- and the database
stored a name the index did not carry. The gate caught both. `audit_index.py` now reports any row
whose name carries a pipe, and the generator refuses to quote a subject that has one.

**A queue row is one line.** A literal can hold a line break, and the line break split the row: 323
rows of the first queue build were fragments of other rows. `make_medium_queue.py` folds every cell
onto one line now.

## Reproduce / verify

```powershell
cd F:\LocalExile-RE-Database
python -I -X utf8 scripts/re/naming/validate_ledger.py Agents/docs/re/cloud-naming-2026-12-02-small3/names.jsonl
python -I -X utf8 scripts/re/naming/audit_index.py
python -I -X utf8 scripts/re/naming/band_coverage.py 128 512
python -I scripts/re/re_db.py build && python -I scripts/re/re_db.py check && python -I scripts/re/re_db.py golden
```
