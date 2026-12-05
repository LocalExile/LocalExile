# Cloud naming, 2026-12-02: what was accepted and what was not

The ledger is [`names.jsonl`](names.jsonl) (37,054 records, 33,270 distinct addresses), from a
run over the patched client, sha256 `f98b0d4d…`, whose `.text` section is byte-identical to the
release's (`ba8ebaaebcff04e7…`) - so every code address in it holds for `3.29.3c`, which is the
only identity this page relies on. The run's own summary is [`REPORT.md`](REPORT.md).

The identity was checked here, not taken on trust: every one of the **179,119 anchors** in the
ledger matches byte-for-byte at its address in the release's `Game.exe`, and the 28,047
function bodies the ledger hashes over their whole extent match their recorded digest. The
5,223 records that carry a fragment map hash over something other than a byte range (their
bodies are split into basic blocks); their anchors still match, and the field the project's
tools do not read was left as it came.

**27,445 accepted** into the address index (27,232 read in the disassembler, 213 read in the
client's own data), each with its evidence in the database's proposal table.
**3,926 dropped** as exact copies of names the index already owns.
**1,020 left as disputes**: the index names those addresses and the run named them differently,
and the index wins until someone reads the body with both readings in hand.
**879 stay "not established"**: the run looked and could not tell, and each says what is missing.
They carry no name, so they are not in the index; they are in the ledger.

## What the run named

The bulk is what a client binary is mostly made of - 17,382 helpers, 4,502 factories and 1,635
constructors - and the useful part is the families it could close:

* the message classes' own vtables, so every C→S and S→C writer now sits next to the layout it
  writes (`0x00e4`, `0x0059`, `0x012f`, ...);
* the `*_Row` table loaders, one per table, each naming the table it asks for;
* the UI leaves, by the control name the client itself gives them;
* the render passes and the stat calculators.

## Where the index stands and the run's record is worse

| address | why the index wins |
|---|---|
| `0x141f99e90` | the index names the field widths of `0x0059`/`0x005a` (4B@+10, 2B@+14, ...); the run says "16 bytes including opcode" |
| `0x140d291c0`, `0x140d27220` | the index gives the size of the whole function ("141 bytes", "106 bytes"); the run says what the sender sends |
| `0x1435ca8b0` | the index's row carries the writer and the vtable in one cell; the run names the vtable alone |
| `0x140e35f40` | the index's "component registration" is what the component registry study recorded; the run calls it a "registered store constructor" |

## Where the run adds a detail the index lacks

Kept out of the index for now, because the index's names are the ones the project cites:

* `0x140911210` - the run notes the id is dynamic (a `u16` at `+8`) and big-endian, where the
  index says "byte-swapped u16 id".
* `0x1421669d0` - the run reads the sender's arguments (a `u32`, an 8-byte block over the
  `+0x14`/`+0x18` fields, a float), where the index gives the byte layout alone.
* `0x140a02f40` - the run reads what the `0x012f` sender does with the argument's `+0x50` wide
  string, which the index's row does not mention.

## Still open

The 1,020 disputes are two readings of the same body. Most are the same claim worded
differently - 74 of them start with the same words - and the rest are the run naming a message
writer where the index names a field layout. Settling any of them means reading the body a third
time with both readings in hand, which is work for whoever next touches those functions. The
`0x140e35f40` case is the one with a decision attached: the component registry study
([`components.json`](../components.json)) records that address as the registration point, and
the run's "registered store constructor" may be the same function seen from inside.

## What the run found that the project needs

* The naming families are now enumerable: `*_Row` table loaders, UI leaves, message writers,
  render passes and stat calculators each have a shape, so the next batch can be dispatched by
  family instead of address.
* The addresses the run could not establish are not noise: each of the 879 says what reading is
  still missing, which is the shortest way back to them.
