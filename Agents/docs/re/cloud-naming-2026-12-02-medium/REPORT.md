# Medium-function naming run (2026-12-02): 0.5-2 KB, four parallel agents

Lead: `lead`. Four teammates (`namer-1` … `namer-4`) worked eleven disjoint address slices of
unnamed client functions between 513 and 2047 bytes. Ledger: `names.jsonl` in this directory
(480 records, itself `names-a` … `names-k` concatenated). Sibling campaign
`cloud-naming-2026-12-02-batch2/` names functions of 512 bytes or less and is untouched by this run.

## Result

| | |
|---|---|
| records | 480 (479 `candidate`, 1 `not-established`) |
| address-index rows added | 479, in two sections of `Agents/docs/protocol/address-index.md` |
| proposals attached (state `candidate`) | 479, in `scripts/re/proposals.json` |
| anchors | 949 instruction anchors, every one byte-verified against `Client/Game.patched.exe` |
| validator | `validate_ledger.py` → 480 good, 0 rejected |
| gate | `re_db.py build && check` clean; `golden` at its pre-existing 7 failures (`InstanceProtocol.cs` anchors), unchanged by this run |
| band coverage | 0.5-2 KB named functions 4,839/21,446 (22.6%) → 5,318/21,446 (24.8%) |

Roles: handler 123, helper 85, writer 80, parser 74, ctor 55, factory 18, read 18, loader 11,
calculator 7, dispatch 4, render 3, other 2. 28 records are bundled-library code named as such
(`curl:`, `FreeType`, `CryptoPP`, `UCRT`, `Vulkan`, `MSVC`), so they are not mistaken for gameplay.

## Families that deliberately share one name

Same meaning, same spelling — the project rule, not an accident:

- **7 ×** `Aura target-flag name table initializer: 29 wstrings from AffectsSelf to AffectsFriendlyNPCs, plus atexit`
  (0x140004610, 0x140004e60, 0x140005db0, 0x140006420, 0x140006c70, 0x1400071d0, 0x1400079b0).
  Seven static blocks, same 29 wide strings, different destination globals.
- **2 ×** gamepad legend anchor child (0x1406fc940, 0x1407180c0) — same toggle literal, different
  parent slot and anchor constant.
- **2 ×** fontconfig property setter (0x142d2de40, 0x142d2ea10).
- **2 ×** projectile fall effect (0x1413760a0, 0x141435c10) — identical literals and callee sets; the
  first additionally runs the impact relocation helper.

## Review pile

Names whose subject rests on weaker evidence than the rest. Each one is already in the index, so a
reviewer who disagrees writes a dispute or a new row; nothing here is a guess dressed as a fact.

- 0x141014b30 shader-cache stats probe (subject rests on a callee description)
- 0x1403a30b0 "Betrayal" row ctor (the subject comes only from the `Art/2DArt/UIImages/InGame/Betrayal/` prefix)
- 0x1400f4de0 EpicPortal self-relaunch (literal-strong, but a launcher path, not gameplay)
- 0x141869cb0 mageId list loader (the two literals are the whole evidence)
- 0x14167f3d0 caravan joint helper ("caravan" rests on the `caravan_jntBnd` literal alone)
- 0x1400f1c10 static table initializer whose five index/value pairs have no visible subject
- 0x1405de1e0 Necropolis lantern state update, 0x14078b2a0 atlas memory line, 0x1406d2a20 hot_area child
- 0x14094c870 / 0x14094d5f0 both keyed to `Variables`; 0x1409f33e0 loaded_build label; 0x140b04a40 item text export (destination buffer not traced)
- 0x142c2b830 / 0x142c2c280 curl header appenders split HTTP/RTSP vs proxy CONNECT on caller evidence

## Escalate-worthy findings

- **0x1429a3e70 is a WMI hardware fingerprint** — four WQL queries on `ROOT\CIMV2` (fixed-disk serial,
  baseboard serial, ProcessorID, Win32_ComputerSystemProduct UUID). Client behaviour worth documenting.
- **0x14070f5e0 carries its own symbol in an error string**: `SacrificeHideoutHudElement::OnClientInstanceSessionChanged
  | Failed to find SacrificeCounter object`.
- 0x141d7f3f0 terrain plugin registry names thirteen league plugins (Delve/IncursionTemple/Affliction/…).
- 0x141e628d0 entity serialisation properties (closest to wire behaviour in its slice).
- 0x141e45bc0 transitionable component, with `Not enough states in Transitionable component` and
  `Cannot transition to that state`.
- 0x140100ad0 second-instance handoff: named mutex, WM_COPYDATA 0x4a to `POEWindowClass`.

## One bad queue row

0x140cef032 (queue-5) is a cold/hot fragment, not a function entry: address not 16-byte aligned,
no prologue, arguments read from fixed stack slots. It is kept as `not-established` with that
reasoning. It has no index row, because an unnamed address has no symbol to hang a proposal on —
the ledger is the record.

Queue-9's `callers`/`callees` columns are all `0` (queue generator wrote placeholders); the
per-function evidence pack still reports the real counts, so no name rests on them.

## Tooling fixed during the run

- `scripts/re/naming/evidence.py` — crashed with `TypeError` when a callee edge had no address
  (`callee_va` NULL); it now prints `null` for that address.
- `scripts/re/naming/validate_ledger.py` — an integer `va` was silently re-read as hexadecimal text
  and validated against a different address; it now requires the string form `0x<hex>`.
- `scripts/re_db_ingest.py` — the role list was missing `parser`, `loader`, `render`, `calculator`,
  which `validate_ledger.py` and the brief both accept; the two lists now agree.
- `scripts/re/naming/ida_disasm.py` — new helper that disassembles functions inside idalib
  (`idarun.py Client/Game.patched.exe scripts/re/naming/ida_disasm.py <va>…`). **Not used in this run**:
  the local IDA database fails to open (`FATAL ERROR: internal error 1228`), which the idarun docstring
  attributes to a database copied while IDA had it open or written by another version. The decompiled C
  in `data/decomp.db` (`re_db_decomp.py src`) plus capstone anchors covered every row instead.

## How the numbers were produced

Queue: `data/decomp.db` root functions (`thunk_of IS NULL`, `status = 'ok'`, 513-2047 bytes), not in
`address_map`, carrying at least one nameable literal that is not a bundled library's; identical
bodies deduplicated by `bytes_sha256`, at most 4 copies per literal set, and the later waves also
excluded literal sets already queued and rows whose literals are D3D12/DXGI/FSR/HLSL. Slices are
disjoint in address order (`queue.json`).

Per row an agent read the evidence pack, and where the 120-line head did not settle the role, the
whole decompiled body. Anchors were read and disassembled straight from the PE (byte-exact by
construction). Names were then machine-checked: `validate_ledger.py` (schema, roles, evidence
classes, anchor bytes against the PE, no renaming, no address in a name, no hedging), the ingest
schema, and a literal audit that every quoted literal in a name occurs in the strings that function
reads (479 names checked, 6 explainable exceptions: 5-6 character inline wide strings, a UTF-16
line the string table does not hold, and elided forms such as `...SelectWarrior`).
