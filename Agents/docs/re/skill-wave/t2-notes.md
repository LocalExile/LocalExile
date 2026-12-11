# t2 naming wave — passive-tree graphics / build files, 0x1409e0000–0x1409f6800

Worker: `naming-t2`. Ledger: `t2-naming.jsonl` (one line per worklist address).

## Coverage

| | count |
|---|---|
| worklist addresses | 82 |
| named (`state=candidate`) | 10 |
| out of scope | 72 |
| not established | 0 |

Out-of-scope breakdown: **55 compiler-generated CRT error stubs**, **1 alignment-padding
artifact**, **16 generic UI-framework helpers** (element visibility/asset-slot/observer,
caption and shop text, one hierarchy thunk).

Method: `scripts/re/re_db_decomp.py at|src|callers|callees|strings`, `data/decomp.db`
(`function`, `call`, `dataref`, `string_ref`, `vtable_slot`), and `data/re.db`
(`address_map`/`symbol`) for the names of addresses outside the range. Raw-byte anchors
were read from `F:\LxClient\Game.patched.exe`. Note the section delta: `.text`
VirtualAddress `0x1000` vs PointerToRawData `0x400`, so **file offset = RVA − 0xC00**;
reading at the bare RVA yields bytes shifted by 0xC00 and makes real prologues look like
data.

## The 72 out-of-scope lines are not a guess

* 55 entries are six bytes of `90 e8 xx xx xx xx` — `nop; call <noreturn CRT helper>`.
  Targets: `0x142cfbfec` (invalid-parameter → Watson abort) ×29, `0x1400ec5c0`
  (string too long) ×14, `0x1400ec520` (vector length) ×10, `0x142c70680` ×1,
  `0x1400efb60` ×1. These are the compiler's inline cold paths for vector/string
  checks, not functions; they have no body, no callers, no descending edge. Every line
  carries the raw bytes and the resolved target.
* `0x1409e6f9d` is `cc cc cc 48 89 5c 24 18` — int3 padding followed by the middle of
  another routine. Ghidra invented a one-byte function there.
* The 16 generic UI helpers were excluded by body, not by address: they touch bit 11 of
  `+0x1e8`, the `+0x4f8` observer list, counted handles at `+0x728`, the `+0x2a0` list
  control, etc. None references a passive tree table, a `Passive*`/`SkillIcons` art
  path, a passive packet, or `/Builds`.

## The 10 named functions

| va | name | role | evidence |
|---|---|---|---|
| 0x1409e11c0 | connection-art bands from the tree origin + art extents | helper | inferred-from-caller (only caller = `PassiveSkillTreeConnectionArtDescriptions` request) |
| 0x1409ec050 | one sheet band rect (11/12 px art height) | helper | read-in-disassembler |
| 0x1409ec0c0 | six frame band rects, normal vs alternate layout | helper | read-in-disassembler |
| 0x1409ec200 | four-entry connection-art record (3 curve sheets + rect) | helper | inferred-from-caller (3 call sites in the tree builder) |
| 0x1409ed710 | three refcounted art handles for a tree variant | lookup | inferred-from-caller (tree window + connection-art setter) |
| 0x1409e3d30 | tail-forward the build-name lookup to the panel child | thunk | read-in-disassembler (`mov rcx,[rcx+0xd8]; … jmp`) |
| 0x1409ef4c0 | saved build select-by-name over the 0x60-byte entry vector | lookup | read-in-disassembler |
| 0x1409f0820 | saved build list refresh + re-select + summary rebuild | update | read-in-disassembler |
| 0x1409f0af0 | allocated-state pass over allocated/unallocated node vectors | update | inferred-from-caller |
| 0x1409f15f0 | node id / ascendancy id+value collector | helper | read-in-disassembler |

Two small wrappers stay unnamed on purpose: `0x1409e11c0`'s and `0x1409ec0c0`'s band
*ladders* are visible in the code (82/162/335/493/662/846 and 88/168/341/499/668/842,
with an alternate ladder stepping 335/339, 493/494, 662/664, 846/842), but nothing in
the binary says which ladder entry is which art tier. The name therefore stays at
"six stacked bands" rather than inventing a per-tier vocabulary.

## Findings worth carrying into the index

1. **The passive-tree band layout is code, not data.** The three layout globals
   (`0x144743de4` = 16.0-or-0 padding, `0x144743df8`, `0x144743df9` = the two layout
   booleans) are read only by `0x1409e74c0`, `0x1409ec050` and `0x1409ec0c0`, and are
   initialised once inside the tree graphics builder from a caller flag. The
   `PassiveSkillTreeConnectionArtDescriptions` table has exactly **one row**
   (`ConnectionArt=0`, columns `16,12,7,80`), so the six-band geometry cannot come from
   the table — the table row does not describe bands at all. Anyone regenerating that
   table will not move the art.

2. **Six band ladders appear twice with different bases.** `0x1409e11c0` (connection-art
   table path) and `0x1409ec0c0` (tree drawing) build the same six-band stack with bases
   offset by ~6 px and heights of 11/12 px. Two code paths agreeing on the ladder while
   the table says nothing is the strongest evidence that the tiers are a fixed art
   convention.

3. **Tree art is built as 4-entry records, one per layout.** Each record is three
   resolved curve sheets (`PassiveSkillScreenCurves{Active,Intermediate,Normal}*Together.dds`,
   with Atlas/Breach/Alt variants substituted by the caller's `param_3`) plus a
   rectangle. `0x1409e74c0` builds these per variant and appends them via `0x140299f90`.

4. **`/Builds` selection is a linear wide-string compare over a 0x60-byte entry vector,
   and the panel re-reads the directory every time.** `0x1409f0820` calls the `/Builds`
   loader (`0x1409ef9a0`, "Failed to open passive tree build file: \"") and then re-finds
   the previously selected build *by name*. `0x1409ef4c0` repeats the compare after a
   refresh. There is no id — the name is the identity, which matters for any build-file
   round-trip we implement.

5. **Allocated state is re-derived client-side, not streamed.** `0x1409f0af0` walks two
   separate node vectors — allocated at `+0x2b0`, unallocated at `+0x2e0` — and writes
   node-element flag `+0x622` and stack count `+0x624`, then calls the allocated-glow
   intern (`0x1409accc0`, `PassiveSkillScreenAllocatedGlow`). The glow is therefore a
   function of list membership plus a per-node stack count, from packet `0x0038`-class
   data, not a server-sent flag.

## Caveats / where I would look next

* `0x1409f3ad0` is filed out-of-scope but is the one I would check first if the Lead
  wants more coverage: it places two tapered quads on a circle (radius scale 0/2.0/2.857,
  angles `θ` and `θ+π`) and resolves their UI geometry. Its caller chain leaves this
  translation unit, and it references no tree table or art string, so it is not
  skill-provable — but "ring of art segments" is exactly the shape of ascendancy-ring or
  jewel-radius rendering.
* `vtable_slot` in `data/decomp.db` has **no row** for any address in this range, so
  "0 direct callers" here means "not called by a recovered edge", not "dead". The
  functions with zero callers but real bodies are plausibly virtual methods of classes
  whose vtables were not recovered.
* Functions marked out-of-scope are not claimed to be unreachable from the skill screen;
  they are claimed to carry no skill semantics of their own.
