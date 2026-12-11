# Wave 3 (2026-12-02): nothing left to name, and the writer lock

## What happened

After wave 2 the queue builder reported **128** unnamed small functions. Naming them was prepared
(`lead_batch_wave3.py`), but by the time the ledger was reviewed, every one of the 128 had already
been named by the concurrent medium-and-large-function run — `evidence.py` reported
`ALREADY NAMED` for the first three checked, and a fresh `make_wave2.py` run found
**0 unnamed candidates**.

So wave 3 adds no names. Its ledger (`names-lead-wave3.jsonl`) is kept only as the evidence of that
check: 12 of the 128 still looked nameable to the mechanical pass, but all 12 are already named, so
none of them would pass `validate_ledger.py` against the current index.

## The writer lock (the actual deliverable of this turn)

`scripts/re/naming/lock.py`:

- `commit_lock("label")` context manager on `data/re.db.commit.lock`;
- exclusive create, owner pid + label in the file;
- a stale lock from a dead pid is reclaimed automatically;
- a live owner is waited for (default 300 s) and reported as
  `another naming run is committing (...)` instead of being interleaved.

`scripts/re/naming/commit_wave.py` commits one wave as a single critical section:

1. append the ledger's rows to `address-index.md`;
2. rebuild `data/re.db`;
3. promote the ledger's accepted proposals into `proposals.json`;
4. rebuild again;
5. run `re_db.py check`.

Usage:

```powershell
cd F:\LocalExile-RE-Database
python -I -X utf8 scripts/re/naming/commit_wave.py `
  --ledger Agents/docs/re/cloud-naming-2026-12-02-batch2/wave2/names.jsonl `
  --title "Names from the 2026-12-02 small-function batch, wave 2" `
  --note "710 functions named from the disassembly in the wave-2 ledger."
```

The lock only helps runs that use it; the concurrent medium-and-large run does not. Until it does,
a commit can still be overwritten by that run rebuilding from an index it read earlier.

## Final state at the end of this turn

- `re_db.py check`: the database agrees with its sources.
- `re_db.py golden`: 31/38, the same seven pre-existing `server-*` failures.
- `address-index.md`: 52,788 address rows.
- `data/re.db`: 55,713 symbols.
- unnamed small candidates under the wave-2 queue definition: **0**.
