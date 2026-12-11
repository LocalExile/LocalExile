# Small-function naming batch, wave 2 (2026-12-02): 838 names

The functions of 512 bytes or less that the first small-function pass did not reach.

## What was done

`queue.py` rebuilt the remaining queue from `data/decomp.db`: root functions with `size <= 512`,
no thunk, not named in the database, touching at least one nameable literal that is not a bundled
library's. After wave 1 it held **838 candidates**, split into three disjoint address slices.

Three naming agents worked the slices, each reading the body of every function it named:

| slice | ledger | records |
|---|---|---|
| queue-1, rows 1-280 | `names-d.jsonl` | 280 |
| queue-2, rows 1-280 | `names-e.jsonl` | 280 |
| queue-3, rows 1-278 | `names-f.jsonl` + `names-library.jsonl` | 156 + 122 |
| **total** | | **838** |

Every one of the 838 functions turned out to load a literal that says what it is, so **every record
is a candidate**: 838 candidates, 0 not-established. 1,192 instruction anchors, every one read at
its VA in `Client/Game.patched.exe`. Roles: helper 382, writer 112, handler 111, read 90, other 78,
ctor 29, factory 10, parser 8.

Truncated tail literals (the client's literal pool deduplicates shared tails, so a literal can be
stored as `tate_name` when the body compares against the full `state_name`) were recovered from the
binary before naming: `recover_literal.py` reads the bytes before the stored VA and rewrites the
quoted literal only when the recovery is a plain token that ends with the stored text.

## The bundled-library records

Slice 3's first pass marked 122 records `not-established` because they are statically linked
third-party code. That is the wrong call for this project: the index already names bundled code
with a library prefix (`curl:` 14, `FreeType` 10, `Crypto++`, `UCRT`, `D3D*`), and a prefixed name
says more than "we could not tell". They were re-named:

| prefix | records |
|---|---|
| `curl:` | 31 |
| `MSVC CRT:` | 31 |
| `FreeType:` | 29 |
| `MSVC C++/CLI:` | 21 |
| `OpenSSL:` | 6 |
| `Oodle:` | 3 |
| `MSVC undecorator:` | 1 |

One of them, `0x142cef364`, is **not** C++/CLI: its body is the MSVC undecorator
(`DName UnDecorator::getPtrRefDataType(DName*, int)`), and the index already carries names for that
family, so it was named `MSVC undecorator pointer and reference data type decoder`.

Nineteen of the C++/CLI records are byte-identical helpers (the same `nullptr` literal, the same
throw path) and therefore share one name -- one meaning, one name.

## Families that deliberately share one name

Thirty-four names are carried by two or three addresses each, because those addresses do the same
thing: three `vk::Device::createFenceUnique` failure stubs, three unsupported-`CaptureTexture`
throwers, two each for `Queue::submit`, `createDescriptorPoolUnique`, `createDescriptorSetLayoutUnique`
and `createImageViewUnique`, and the `ElementalHit` / `Puncture` / `Frenzy` ActionType registrars.
The index already allowed 1,611 such groups.

## How it reached the database

1. `merge_wave2.py` merged the four hand-written ledgers into `wave2/names.jsonl` (838 records) and
   moved the two superseded mechanical ledgers out of the wave-2 directory.
2. `re_db_ingest.py --write`: 838 records kept, 0 rejected, 0 copies of index names.
3. `append_index.py`: 837 rows appended (one address, `0x1414a1b80`, was already named by the
   medium band; the small-function slice's name for it is the better one, so it was handed over).
4. `re_db.py build` -> `check`: **the database agrees with its sources**.
5. `promote_pending.py` and `promote_ledger.py`: the proposals attached to their rebuilt symbols.

## Gate state

- `re_db.py check`: pass.
- `re_db.py golden`: 31/38, the same seven `server-*` questions that already failed before this
  batch (their `InstanceProtocol.cs` anchor lines moved). This batch changed none of them.

## The concurrency incident (2026-12-02 21:30-22:10) and what it teaches

Two naming runs were publishing at the same time: this wave (small functions) and the
medium-and-large wave. They shared `address-index.md`, `scripts/re/proposals.json` and `data/re.db`
with no writer lock, and they overwrote each other repeatedly. What actually went wrong, in order:

1. A **build that was already in flight** read the index at 21:42:46 and wrote `re.db` at 21:44:10 --
   after the index had been corrected at 21:43:59. The stale build silently undid the correction.
2. The wave was first ingested from a **mechanical pass** whose fallback name was
   `Function handling the '<literal>' literal`. That merged ledger stayed on disk, so every later
   ingest of it re-applied the placeholders over the hand-written names. That is how 710 rows of
   placeholder names came back three times.
3. The medium wave's rows were briefly in the index with **empty names** (the not-established records
   have no name to write), which the database's coverage rule rejects.

Recovery, and the state it left:

- `lead_publish.py` does the whole commit in one pass -- reset the section, clear the waiting
  proposals, ingest, append the rows, rebuild, gate, promote -- so no half-applied state survives a
  failure. `prune_orphans.py` drops the proposals whose symbol the index cannot account for, which
  is what a reset-then-republish leaves behind.
- The merged ledgers were rebuilt from the per-slice ledgers, and the superseded ones moved out of
  the directory, so an ingest of that directory now produces the hand-written names.
- `audit_index.py` reports any index row with an empty name.

**The rule that follows:** *the merged ledger is the ingest's input, so it must never hold a name
that has been superseded*, and two runs that share an index and a database need a serialized commit
step rather than independent ones.

## Notes and open work

- One address, `0x1414a1b80`, sat in both queues (the bands meet at 512 bytes). It is now named by
  the small-function slice, from the body it read, rather than by the medium pass's callee.
- The small-function band is now exhausted: every candidate it held has a name.

## Addresses worth a maintainer's eye

| address | why |
|---|---|
| `0x140e95ae0` | the only `DXGI:`-prefixed name in the slice; its identity rests on the named caller and callees, not on a game-side literal |
| `0x140ec93c0` | `D3D11: deferred context device resource ctor` -- the identity rests on the caller plus the API literal |
| `0x14121a2b0` | `Integer randomization constraint builder: adds the 'EquivalentTo' condition node` -- what `EquivalentTo` names could not be established |
| `0x14122ba10` | `Named value lookup: compares the key against 'ValueNames'` -- the one row in the Crypto++ neighbourhood with no CryptoPP marker, so no library prefix was used |
| `0x140f1e990` | `Allocation statistics JSON writer` -- the `CustomData` / `Offset` key roles are inferred from the writer's call order |
| `0x141696380` | `'noscroll'` really is the stored literal, next to `'caravan'`, in the spatial grid lookup |
| `0x14177b620` | a pooled 56-byte tail, `on_phrecian_magistrate_character_effect_waypoint_updated`; the code copies exactly those bytes and no prefix was invented, but the pool may hold a longer original elsewhere |

## Reproduce / verify

```powershell
cd F:\LocalExile-RE-Database
python -I -X utf8 scripts/re/naming/validate_ledger.py Agents/docs/re/cloud-naming-2026-12-02-batch2/wave2/names.jsonl
python -I -X utf8 scripts/re/naming/lead_publish.py --write
python -I scripts/re/re_db.py build && python -I scripts/re/re_db.py check && python -I scripts/re/re_db.py golden
```
