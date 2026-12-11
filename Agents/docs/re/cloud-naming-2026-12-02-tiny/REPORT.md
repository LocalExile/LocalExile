# Small-function naming, wave 4 (2026-12-02): the smallest functions, where evidence reaches

The band under 128 bytes, taking everything that some evidence could still identify. The lead's wave.

## The queue

`make_tiny_queue.py --out Agents/docs/re/cloud-naming-2026-12-02-tiny` wrote the queue from
`data/decomp.db`: every root function under 128 bytes that the database does not name yet, **and**
that one of three things still identifies:

  * it has a caller, so the caller's name says what family it belongs to;
  * it loads a literal, so the literal says what it is about;
  * it fills a virtual slot, so the class it overrides says what it is.

**17,220** rows, in 44 contiguous, disjoint queues.

The band holds 157,194 unnamed functions. 94% of them have no caller at all, and 99% of those are
template instantiations and compiler-generated helpers nothing reaches. This wave takes the
identifiable remainder; the unreachable bulk is wave 5.

## What the evidence supports

1. **a literal the function loads** -- the literal is the subject;
2. **a virtual slot it fills** -- the class it overrides is the subject: `MSVC STL: std::exception
   virtual slot 0`, `exprtk: exprtk::details::assignment_vec_op_node virtual slot 2`;
3. **an already-named caller** -- the caller's own description is the subject, and the name says so
   plainly: `Locked global locale getter helper`, `OodleLZ_Decompress helper`;
4. **an already-named callee** -- the callee's description is the subject.

**The needle map.** A published name replaces the description it was named from, so a later pass
that finds that function as a callee has lost what it needed. `needle_map.py` recovers the
description each name was built from, keyed by address: 18,985 addresses carry one after this wave.

**Static table initializers.** A void function that nothing calls, that copies a literal into a
global and registers an atexit handler for it, is not a handler -- it is a static initializer, and
the name says so: `Static string table initializer: 'Art/2DArt/UIImages/InGame/CustomBorderFrames/.*'`.

**The error path.** A function that loads a message and then builds an error object and raises it is
raising that error; the wide string it copies on the way is not what it is for. Those are named
`'<message>' raises the error`, not `'<message>' copies a wide string`.

## Results

| | |
|---|---|
| records | 17,220 |
| candidates (named) | 15,604 (91%) |
| not-established | 1,616 |
| distinct names | 3,998 |
| evidence | `read-in-disassembler` 7,963, `inferred-from-caller` 7,641 |
| roles | helper 10,890, vtable-slot 4,710 |

The 4,710 virtual slots are 99.7% library classes -- `std::exception`, `std::_Generic_error_category`,
`std::locale::_Locimp`, `exprtk::details::T0oT1oT2oT3_sf4ext` -- and the class name is the subject,
so these are the most precise names in the batch.

## The 1,616 not-established

Each one has no literal, no virtual slot, and no caller that carries a name. The ledger says so per
record: *no literal, no virtual slot, and no caller that carries a name, so nothing identifies its
subject*.

## The gate caught a collision

One name in this batch was named after its caller -- `player Inventories component helper` -- and
that made it answer the golden question "Which function reads the player's Inventories component?"
just as well as the reader does. The golden set is the knowledge base's own query, so the name was
wrong twice over: it answered a question it should not answer, and it did not say what the function
is.

The body says what it is: it decrements the reference count of the members at +0x58 and +0x70 under
a lock and clears the pointers. The name is now `Destructor: releases the reference-counted members
at +0x58 and +0x70`.

## Two lessons the tooling had to learn

**A proposal must follow a rename.** A proposal names a symbol, and a symbol's id is built from its
name. When a name changes, the id changes, and a proposal written against the old id names a symbol
that will not exist -- the build refuses it. `prune_orphans.py` now re-points such a proposal at
the address's current symbol id instead of dropping it, so a correction does not lose the evidence.

**A name cannot carry a pipe.** An index row is `| address | kind | name |` and the database splits
it on `|`. Two names in wave 3 quoted a literal with a pipe in it and the database stored a name the
index did not carry. The generator refuses to quote such a subject, and `audit_index.py` reports any
row whose name carries one.

## Reproduce / verify

```powershell
cd F:\LocalExile-RE-Database
python -I -X utf8 scripts/re/naming/validate_ledger.py Agents/docs/re/cloud-naming-2026-12-02-tiny/names.jsonl
python -I -X utf8 scripts/re/naming/audit_index.py
python -I scripts/re/re_db.py build && python -I scripts/re/re_db.py check && python -I scripts/re/re_db.py golden
```
