# Game vtable-slot batch (2026-12-02): 26 names

## Why this batch

After wave 2 the queue of "≤512 B, has a nameable literal" functions reached zero, and a fresh
size-bucket count (512-1024, 1024-2048, 2048-5120, 5120+) also returned zero: every function that
carries a readable literal has already been named, by this batch or by the concurrent
medium-and-large run.

The remaining population is compiler-generated and library code. Two counts make that concrete:

- unnamed thunks: 0;
- unnamed functions whose body is a single call to a named function: 84,918, almost all
  `atexit(FUN_x)` stubs and template instantiations (the same body repeated thousands of times);
- unnamed vtable slots: 4,947, of which 4,881 are `std::`, `exprtk::` or `spirv_cross::`.

The last identifiable game-side group is **26 vtable slots** of the game's expression parser and
runtime classes (`Utility::ExpressionImpl::*`, `Utility::IExpression`, `Utility::ExpressionParser`,
`charNode`, `_ExceptionPtr_normal`). Each is named from the class and slot the `vtable_slot` table
records, plus what the body head actually does:

| example | name |
|---|---|
| `0x142a2d510` | `Utility::ExpressionImpl::length vtable slot 1: sums the squares of the float range` |
| `0x142a31060` | `Utility::ExpressionImpl::Parser vtable slot 0: deleting destructor` |
| `0x1401d8c00` | `Utility::ExpressionImpl::ErrorExpr vtable slot 1: returns zero` |

Evidence class is `read-in-disassembler`; every record anchors on the function entry.

## How it was committed

Through `scripts/re/naming/commit_wave.py`, which holds `data/re.db.commit.lock` across
append → build → promote → build → check. The rebuild still had to be retried: a concurrent
Windows-native process (invisible to Git Bash's `ps`) held `re.db`; the retry loop in
`commit_wave.py` waited it out and the build then succeeded.

## Result

- 26 rows appended under "Names from the 2026-12-02 game vtable-slot batch";
- symbols 55,713 → 55,739;
- `re_db.py check`: the database agrees with its sources;
- `re_db.py golden`: 31/38, the same seven pre-existing `server-*` failures.

## What is left, honestly

There is no large, high-value naming batch left under defensible evidence:

- literature-bearing functions: 0 unnamed;
- thunks: 0 unnamed;
- the 84,918 single-call stubs are `atexit` registrations and template copies, where a name would
  be a near-duplicate of thousands of others and would add noise, not knowledge;
- the 4,881 library vtable slots belong to `std`/`exprtk`/`spirv_cross` and should stay unnamed.

What would still be worth doing is deeper, not wider: reading a specific unnamed helper because a
protocol or component claim depends on it. That is the workflow the database skill describes
(`evidence` → `proposal` → review), and it should be driven by a question, not by address order.
