# Small-function naming batch (2026-12-02): 740 names

## What was done

The queue was built from `data/decomp.db`: root functions with `size <= 512`, no thunk, not named
in the database, touching at least one nameable literal that is not a bundled library's. It holds
**1,578 candidates**, split into three disjoint address slices (`queue-1.tsv` ... `queue-3.tsv`).

Three naming agents plus the lead worked the slices:

| lane | slice | records |
|---|---|---|
| naming-a | queue-1, rows 1-180 | 180 |
| naming-b | queue-2, all 526 rows | 526 |
| lead | queue-3, rows 121-154 | 34 |
| **total applied** | | **740** |

Every record carries `evidence_class: read-in-disassembler` and at least one anchor whose bytes
were checked against `Client/Game.patched.exe`; names were derived from the literals the function
itself loads (or the component/registry name it returns), plus the role read from its body.

`scripts/re/naming/validate_ledger.py` on the combined `names.jsonl`: **740 good, 0 rejected**.
No candidate duplicates an address the index already named.

## How it reached the database

1. `re_db_ingest.py` dry run: 740 kept, 0 rejected, 0 copies, 740 addresses the database had never
   seen.
2. `re_db_ingest.py --write`: 740 into `proposals.pending.json`.
3. `append_index.py`: 740 rows appended to `Agents/docs/protocol/address-index.md` under
   "Names from the 2026-12-02 small-function batch".
4. `re_db.py build`: symbols 40,736 -> 41,476 (+740); `re_db.py check`: **the database agrees with
   its sources**.
5. `promote_pending.py`: the 740 pending proposals reattached to their rebuilt symbol ids and marked
   accepted; `proposals.json` 27,924 -> 28,664.

## Gate state

- `re_db.py check`: pass.
- `re_db.py golden`: 31/38, the same seven `server-*` questions that already failed before this
  batch (their `InstanceProtocol.cs` anchor lines moved). This batch changed none of them.

## Notes and open work

- 4 names are shared by two addresses each (`Puncture`, `Frenzy`, `ExplosiveHit`, `ElementalHit`
  registration thunks): each action is registered twice, one per side, so the two addresses share
  one description. The index already allowed 1,611 such groups.
- 522 of naming-b's records are the uniform `Registers the '<id>' ActionType code pair with the
  string-keyed registrar` family (45-50 byte stubs calling `0x141947300`).
- Remaining queue: **838 candidates** (mostly queue-3 rows 155-526, plus any rows after the first
  120 of queue-3 that the replacement agent did not reach). A second wave can reuse
  `queue-3.tsv` with disjoint row ranges.
- A concurrent medium-function run wrote 479 candidate proposals and its own index sections during
  this batch; they were left untouched, and its 479 candidates remain `candidate` in
  `proposals.json`.

## Reproduce / verify

```powershell
cd F:\LocalExile-RE-Database
python -I -X utf8 scripts/re/naming/queue.py --out Agents/docs/re/cloud-naming-2026-12-02-batch2
python -I -X utf8 scripts/re/naming/validate_ledger.py Agents/docs/re/cloud-naming-2026-12-02-batch2/names.jsonl
python -I scripts/re/re_db.py build && python -I scripts/re/re_db.py check && python -I scripts/re/re_db.py golden
```
