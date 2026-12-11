# Monster placement, pack density and the boss-room fallback

What the client can and cannot say about where monsters go. The lead's phase 5 of the boss wave
(`Agents/docs/re/boss-and-monsters-brief.md`).

Build: **3.29.3c** (release, build 327984). Every address below was read in that client.

---

## 1. The short answer: the client does not place monsters

This closes three of the four open items in `Agents/docs/protocol/14-monster-packs.md` §4, and the
answer is not "we did not find it". The answer is **it is not in the client**.

**The position arrives from the server.** The monster is created by the S→C `0x2bb` create message.
Its entity header is written by `0x1419c2590` — "world S→C entity header writer: the block at `+0x40`,
a flag byte, htons `+0x36`, then gated u16s" — whose first record is *"network u16 at +0, bytes +3 then
+2, and network u32 at +4"*: the position as two network u16s. The client's side of that message is
`0x141fe6d40` ("0x2bb create object"), and the client then indexes the object into the spatial grid
at `0x141d87640` — "spatial index insert (23×23 buckets, no bounds check)" — **at the position it was
given**.

The server writes that position. `Modules/Core/Game/Monster/Monsters.cs` logs its own spawn:

```
0x02bb create {rarity} monster 0x{id:x} {variety} ... at ({x}, {y}), life {life}, speed {walkSpeed}
```

**The client's only use of `Data/MonsterPacks.dat` is to preload resources.** The table has four
users in the client, and all four are accounted for:

| address | what it is |
|---|---|
| `0x141710520` | the table loader (`Loaders::MonsterPacks`) |
| `0x14170d380` | the table cache getter |
| `0x141e39790` | the **resource preloader** — every string in it is `preload_monster_pack`, `preload_monster_variety`, `preload_buff_visual`, `preload_particle`, … |
| `0x1424d7240` | a handle retainer: it walks the pack handles in 0x18 steps and adjusts their reference counts at `+0x3c` |

None of them chooses a position, a count or a cell. **The official allocation and placement
algorithms live in the official server, and the client is told their result.** No amount of further
client reverse-engineering will produce them.

This is worth stating plainly in the open list, because "remain unknown" reads as a research debt
that can be paid off. It cannot: the client was never given the algorithm. What the client *does*
have is the authoring data (`MonsterPacks.dat`, `MonsterGroupEntries.dat`, `MonsterVarieties.dat`) —
the tables the official server reads to run its own placement.

**Consequences for the server:**

- The **boss-room fallback** (the server's own invention: the walk map's deepest cell from the
  entrance) stays a server invention, and that is the correct state for it. It should be labelled as
  the server's rule, not as the official one. There is no client rule to replace it with.
- The **pack density** (how many members a pack has, and the chance of a magic or rare one) is not in
  the client either: the client's string table contains no `MinCount`, `MaxCount`,
  `BossMonsterSpawnChance` or `BossMonsterCount` — the table is loaded positionally and the client
  never names those columns. The numbers are the official server's, carried in a table the client
  merely ships.
- What the client *can* confirm is the **shape** of the data, which the server already reads.

---

## 2. The emerge rule, which the client does own

The open list asks why **the 13 varieties whose Transitionable is something else are still skipped**
(the ones that "set `num_states`, or pause no clip"). This one is answerable, and the answer is in
the client's Transitionable component.

### What the client does with `num_states`

**`0x141e46070`** — "Transitionable .ot keys: `num_states` (2..127, else "That number of states is
unsupported"), `transition_on_damage_taken`". The body reads the key and does:

```c
if (0x7d < param_3 - 2U) { ... throw "That number of states is unsupported" ... }
bVar6 = (byte)param_3 & 0x7f;
*(byte *)(param_1 + 0xb0) = bVar6;                       // the type's num_states
FUN_141e49bc0((longlong *)(param_1 + 0x40), bVar6 - 1);   // a vector of num_states - 1 records
FUN_141e49bc0((longlong *)(param_1 + 0x78), bVar6 - 1);   // another vector of num_states - 1 records
```

So **`num_states` sizes two vectors of `num_states - 1` records**, at the type's `+0x40` and `+0x78`.
The type constructor `0x141e46340` sets `+0xb0` to **2** when the key is absent, so an undeclared
`num_states` means two states.

**`0x141e45bc0`** — "Transitionable component: binds on_transition, on_untransition and
on_untransition_to_<state> handlers" — is the binder. Decoding its two comparisons gives the key
names exactly:

- `on_untransition` (15 chars) → the generic untransition script, at the type's `+0x28`;
- **`on_transition_to_<N>`** (17 chars, matched as the 8-byte pair `"on_trans" "ition_to"` plus a
  trailing `_`) → the forward record for state N, at the type's `+0x40 + (N - 2) * 0x18`;
- **`on_untransition_to_<N>`** (19 chars) → the reverse record for state N, at the type's
  `+0x78 + (N - 1) * 0x18`.

with three failure modes, each a real error message in the client:

| condition | the client throws |
|---|---|
| `N < 2` for a transition | "Cannot transition to that state" |
| `N < 1` for an untransition | "Cannot untransition to that state" |
| the type has fewer states than `N` | "Not enough states in Transitionable component" |

**`0x141e45a00`** — "Transitionable component constructor: state `+0x120` = 1" — so the component
**starts in state 1**.

**`0x1421c8c80`** — "Transitionable update reader (vtable `0x1435e7d30` +0xa0, S→C 0x2bc): u8 target
state, steps toward it" — is the runtime. Its body:

```c
bVar4 = <the target state byte from the message>;
if (FUN_1421c8f70(param_1) != 0) bVar4 = the type's num_states;   // clamped
bVar1 = the component's current state (+0x120);
while (bVar1 < bVar4) {                       // stepping UP
    the component's state = bVar1 + 1;
    run (the type's generic on_transition, +0x10);
    run (the type's forward record for the new state, +0x40 + (state - 2) * 0x18);
    dispatch;
}
while (bVar4 < bVar1) {                       // stepping DOWN
    the component's state = bVar1 - 1;
    run (the type's generic on_untransition, +0x28);
    run (the type's reverse record for the new state, +0x78 + state * 0x18 - 0x18);
    dispatch;
}
```

### The rule, stated

**A Transitionable type with `num_states = N` has `N - 1` forward transition records
(`on_transition_to_2` … `on_transition_to_N`) and `N - 1` reverse records
(`on_untransition_to_2` … `on_untransition_to_N`). The component starts in state 1, and the server
drives it with S→C `0x2bc`, whose one byte is the target state; the client steps toward it one state
at a time, running the forward record on each step up and the reverse record on each step down,
clamping the target to `num_states` under the player-query condition.**

**Therefore "state 2" means "risen" only when `num_states` is 2.** A two-state type has exactly one
transition, so the emerge protocol — create the monster in state 1, send `0x2bc` with target 2 to
make it rise — is unambiguous. A type with `N > 2` has `N - 1` transitions and the state number alone
no longer says which one is the emerge.

### What the data says

`data/client.db`'s `object_types` carries the columns the server's `MonsterEmerge` already reads
(`transitionable_num_states`, `client_transitionable_create_untransitioned`,
`client_transitionable_create_transitioned`, `client_transitionable_on_transition`,
`client_targetable`, `basic_actions`). Measured on it:

- `transitionable_num_states = 1` for 10,091 types — that is the extractor recording "the key is
  absent", which is the client's default of **2** states (`0x141e46340`).
- Only **seven** types declare an explicit `num_states` *and* carry a `create_untransitioned`:

| type | num_states | `create_untransitioned` |
|---|---|---|
| `Metadata/Monsters/RockGolem/ProclamationGolem` | **3** | `PlayAnimationType( Emerge ); PauseAnimation();` |
| `Metadata/Monsters/Spiders/SpiderBoss/SpiderBoss` | 3 | — |
| `Metadata/Monsters/Totems/TotemMapBossColdPlateau` (+Standalone) | 3 | — |
| `Metadata/Monsters/Totems/TotemMapBossLightningPlateau` (+Standalone) | 3 | — |
| `Metadata/Monsters/Tukohama/TukohamaAncestorTotem` | 3 | — |
| `Metadata/MiscellaneousObjects/Heist/DemolitionistBarrel` | 3 | `Delay( 0.46, { PlayAnimationByIndex(0); } );` — **no `PauseAnimation`** |
| `Metadata/NPC/Act3/ScionCage` | 2 | `PlayAnimationByIndex(0); PauseAnimation();` |

`ProclamationGolem` is the one that matters: it is a monster, its `basic_actions` include `Emerge`,
and its `create_untransitioned` plays the Emerge animation and pauses it — **but it declares three
states**, so the client gives it two forward transitions and the server's "send target state 2 to
rise it" no longer identifies the emerge transition. That is the shape the server's skip rule
protects against, and the client's own code explains why.

The other half of the skip rule — "pauses no clip" — is the same kind of thing seen from the data:
`DemolitionistBarrel` plays its clip but does **not** `PauseAnimation()`, so the monster would not stay
frozen on it.

**Evidence class:** the client's rule is `read-in-disassembler` (`0x141e46070`, `0x141e45bc0`,
`0x141e45a00`, `0x1421c8c80`); the server's skip rule is `read-in-build`
(`Modules/Core/Game/Monster/MonsterEmerge.cs`); the data above is the extracted `.ot` content
(`data/client.db`, `object_types`). The link between them — that a type with more than two states
cannot express "state 2 means risen" — is **inferred** from the two, and is what a live check on
`ProclamationGolem` would confirm.

---

## 3. Grounds

There is **no ground-type grid in the client**. The client's ground vocabulary is:

- the `GroundEffect` and `ClientInternalGroundEffect` components, and the `GroundEffectTypes` table
  (the preloader at `0x141e39790` reads it);
- `Data/MonsterHeights.dat` (10,685 rows: `MonsterVariety`, `MonsterHeightBracket`), read by
  `0x1415a8680` and `0x1415ab7c0`, with the brackets themselves in `MonsterHeightBrackets`
  (`0x142331b10`, 85-byte rows);
- the script helper `GEAL::GetMonsterHeight`.

**`MonsterHeights` is a height, not a ground type.** The terrain itself is the walkability grid — the
two masks in `Agents/docs/protocol/03-area-and-world.md` §7 — and it carries no monster-ground
semantics: nothing in the client maps a terrain cell to "wet beach".

So the open item "**`Grounds` (Drowned on wet beach) is not checked; we have no ground-type grid**"
is answered in the negative: the client has no such grid, and the rule the server wants ("a Drowned
stands on wet beach") is a rule the **official server** applies when it places the monster — the
same place as the pack density in §1. If the server wants it, it has to define it, and label it as
the server's rule.

---

## 4. What this changes, and what it does not

| open item | verdict |
|---|---|
| the 13 skipped emerging varieties | **answered**: the client's `num_states` sizes the transition records, so "state 2 means risen" holds only for two states; the server's skip is right, and `ProclamationGolem` is the type that shows why |
| the boss-room fallback | **not in the client**: the position comes in the `0x2bb` entity header; the fallback stays the server's own rule and should be labelled as such |
| pack density and the rare chance | **not in the client**: the count columns are never named in the client's strings; the numbers are the official server's |
| grounds | **no ground-type grid in the client**: `MonsterHeights` is a height bracket; the wet-beach rule is the official server's |

**Still open after this phase:** the *values* the official server uses — a pack's member count, the
rare chance, the placement cells, the ground rule. Those are not recoverable from the client. The
honest options are to calibrate them from live captures (which the project already does for the
emerge range: "24 cells keeps the emerge on screen", and the `-Walkmaps` capture for the room
points) or to accept them as the server's own parameters and say so in the docs.

---

## 5. One naming fix this phase found

`0x141e60470` is currently named **"'with mod' reads the world area row"**, which is wrong: it is
the Transitionable type's information dump. It prints `"=== <name> Info ==="` and then, for the
transition at the type's `+0xb2`, the three labels **"Transition type: "**, **"Transition destination: "**
and **"Transition enabled: "**, and it retains the type's transition handles. The name in the index
came from a different batch and was never checked against this function.

Proposed: `Transitionable type info: the type's name and each transition's type, destination and
enabled flag`.

---

## Reproduce

```powershell
cd F:\LocalExile-RE-Database
python -I scripts/re/naming/evidence.py 0x141e46070 --lines 60
python -I scripts/re/naming/evidence.py 0x141e45bc0 --lines 60
python -I scripts/re/naming/evidence.py 0x1421c8c80 --lines 60
python -I scripts/re/naming/evidence.py 0x141e39790 --lines 20
```

The decompiled bodies live in `F:\LocalExile-RE-Database\Tools\re\out\full\game\decomp\<xx>\<name>.c`.

The `.ot` data (the `object_types` columns) comes from the server's `data/client.db`, extracted by
`F:\LocalExile-RE-Database\scripts\re\ot_components.py`.
