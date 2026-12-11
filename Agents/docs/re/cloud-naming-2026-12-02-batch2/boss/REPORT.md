# Atlas boss functions (2026-12-02): full vtable-override sweep

## Result: 32 boss-specific vtable methods named

The client's boss-related functions fall into three groups. The first two were already complete;
thisbatch finished the third.

| group | state |
|---|---|
| the 39 boss action constructors (`Shaper*`, `Elder*`, `Maven*`, `Atlas*`, `Guardian`, `Barrel*`, `Crucible*`) | already named |
| the 363 functions that reference a boss-name string | already named |
| the boss action **vtable overrides** (per-action virtual methods) | **32 named in this batch** (4 earlier + 28 here) |

### How the 28 were found

1. `ActionTypes.json` gives each action's `HASH16` (39 boss rows).
2. `actctors`' pairing rule — `mov edx, <HASH16>` then the nearest following `lea rax,[vtable]` —
   maps each action to its real constructor and vtable (no `client.db` needed; the JSON was used
   directly).
3. Each boss vtable was compared slot-by-slot against the shared Action vtable (per-slot majority
   across all boss vtables). Only the differing slots are boss-specific.
4. Every differing slot that was still unnamed was read and named from its body.

The 28 are written in `names-boss-full.jsonl`; 4 more were committed earlier in this batch. 30 of
the 32 are per-action; 4 are shared by the five boss projectile actions (slots 7/44/55/31) and are
named "Boss projectile action vtable slot N: ...".

## Concurrency incident (why this took long)

A concurrent **bulk** naming run wrote ~178k proposals and repeatedly rewrote
`address-index.md` and `data/re.db`, and at one point dropped its own "small-function batch wave 5"
index section while its proposals still referenced those symbols. That made `re_db.py build` abort
with "a proposal names a symbol that is not in the database".

Two fixes were applied:

1. **`re_db_build.py` now skips a proposal whose symbol is not in the index** and prints
   `note: skipped N proposal(s) ...` instead of aborting the whole rebuild. The orphan proposals are
   not facts (their index rows are gone); skipping is correct.
2. Rebuilds were done to `data/re.db.new` and swapped in during a process gap, because the Windows
   file lock blocks `unlink` while a reader holds `re.db`.

The bulk run had also named 20 of these boss functions with generic names derived from their
callees (e.g. "Builds the float pair"). Those index rows were rewritten to the boss-specific names
before the final build.

## Final state

- `re_db.py check`: the database agrees with its sources.
- `re_db.py golden`: 31/38 — only the seven pre-existing `server-*` failures.
- Boss vtable-slot names present for build 3.29.3c: **33** rows (32 unique functions + one
  build-duplicate), each `read-in-disassembler` with an entry anchor.
- `proposals.json` carries the 28 new accepted proposals; builds report 20 skipped orphans left by
  the bulk run.

## What remains, honestly

At the client-function level the boss set is now covered: constructors, string-referencing
functions, and every distinguishable vtable override. What is *not* a client function — the boss
fight constants, phase tables and damage factors — lives in the server's
`Modules/Core/Game/Monster/AtlasBosses.cs` / `ShaperFight.cs`, which is implementation, not
reverse-engineered client code.
