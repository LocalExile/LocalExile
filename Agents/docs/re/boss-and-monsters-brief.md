# Boss and monsters: a deep-dive brief

A prompt for the agent that takes the monster side of the client from "named" to "understood".

This brief is a **work instruction**, not a finding. The findings it produces go into
`Agents/docs/protocol/14-monster-packs.md`, `Agents/docs/protocol/10-chat-and-commands.md` §5 and the
database; this file only says where to look, in what order, and what "done" means.

---

## The prompt

> You are reverse-engineering the monster and boss systems of the Path of Exile 3.29.3c client for the
> LocalExile server.
>
> The client's monster code is **already named** — the naming run of 2026-12-02 left 366 unnamed
> functions in the boss action neighbourhoods and the rest of the band is library code. Your work is
> not naming. Your work is **understanding**: reading the client's monster code and answering the
> questions the project's own documents list as open, then writing the answers down with their
> evidence.
>
> Read `Agents/docs/protocol/14-monster-packs.md` §4 and `Agents/docs/protocol/10-chat-and-commands.md`
> §7 first: they hold the open questions, in the project's own words. They are the spec.
>
> Load the `localexile-re-database` skill before you touch the database, and
> `localexile-client-static-re` before you touch the binary.
>
> Every conclusion you write down carries its source: the address, the build it was read in, and the
> evidence class. Nothing is inferred where it can be read.

---

## The scope: four questions the project already asked

`Agents/docs/protocol/10-chat-and-commands.md` §7 (Open) says, verbatim:

> Monsters: **skills** (their GrantedEffects, so they fight back), the boss life bar (StateMachine
> `boss_life_bar`), the 346 varieties with other components (NPC, ControlZone, …), AI and combat.

`Agents/docs/protocol/14-monster-packs.md` §4 (Open) adds the placement side:

> - Pack density and magic/rare chances are **guesses** (§1); so are the mod counts (§5).
> - `Grounds` (Drowned on wet beach) is not checked; we have no ground-type grid.
> - … the pack rule for the 161 varieties whose Id contains "Emerge": the 85 without a Transitionable
>   are ordinary monsters and are placed now; the 63 whose type waits to rise are placed waiting;
>   **the 13 whose Transitionable is something else are still skipped.**
> - A layout whose room fit finds no boss room at all still places the area's unique bosses: each
>   stands at the walk map's deepest cell from the entrance … **Our fallback, chosen so a seed nobody
>   recorded has its boss; the room itself stays unplaced.**
> - **official allocation and placement algorithms remain unknown.**
> - Each new (area, seed) needs a `-Walkmaps` visit for its room points; without the capture there is
>   no unique boss.

Four questions, then a fifth thread: the placement algorithms. Everything below is ordered so that
each phase feeds the next.

### What kind of work this is

The **extraction is done**. The project already has six monster-specific tools, and their results
are cited in `11-skills.md` and `14-monster-packs.md`: every variety's clips and contact keyframes,
every TakeHit / Emerge / death clip, the component list the client builds from the `.ot` files, the
kit coverage per variety, and which animation each skill's action asks for.

What is missing is the **interpretation**: the step where a client's rule is read, compared with the
server's mirror of it, and written down as a finding with its address. The open lists above are
where that step stopped. A phase of this brief is therefore not "extract the data" — it is "read
this rule, check the server against it, write down what is true".

The two things that make it tractable:

* the client's monster code is **already named**, so a body can be read and its parts referred to by
  what they do;
* the server's side is **already written** — 159 files under `Modules/Core/Game/Monster/` — so every
  rule the client implements has a counterpart to check against, and every place the server guesses
  is a question with an answer somewhere in the client.

---

## The rules that govern the work

From the `localexile-re-database` skill, and from what the last three naming waves learned the hard
way:

| Rule | What it means here |
|---|---|
| **A name says what a thing is, never where it is** | `Monster component deserializer`, not `function at 0x1400689a0`. |
| **Evidence is graded** | `read-in-disassembler` (you read the bytes at that VA in the 3.29.3c client), `read-in-build` (you read it in the server), `inferred-from-caller` (a caller establishes it), `not-established` (you could not). Never present an inference as a reading. |
| **The database is a derived view of the documents** | A finding goes in a document first. The database is rebuilt from the documents; writing only into `data/re.db` loses the work. |
| **The gate decides "done"** | `python -I scripts/re/re_db.py check` and `golden` must pass. |
| **One writer at a time** | The index, `proposals.json` and `data/re.db` are shared with other agents. Take `scripts/re/naming/lock.py`'s `commit_lock` (or use `scripts/re/naming/commit_wave.py`, which takes it) before writing any of them. |
| **The addresses in the docs are the 3.29.3c release's** | Build 327984. A later build's data address must never be written into a doc as the release's. |

---

## What is already done — do not redo it

| Asset | Where |
|---|---|
| 16 boss action constructors, all named | `ShaperBeam` `0x1414541d0`, `ShaperBulletHell` `0x14139ab80`, `MavenBrainChargeBeam` `0x141342ff0`, `MavenMemoryGame` `0x141bc0be0`, `MavenRotatingBeams` `0x1413456a0`, `ElderSiphon` `0x141467430`, `ElderSlammingTentacles` `0x141467f00`, `ElderExpandingNova` `0x141466e10`, `KaruiElderDropArrow` `0x141363410`, `LightningElderBolt` `0x141387aa0`, `LightningElderBouncingOrb` `0x141389650`, `SummonShaperApparition` `0x14124a9f0`, `AtlasCharge` `0x141b563e0`, `AtlasLightningGolemNova` `0x141504e30`, `AtlasSplitForm` `0x141505920`, `CrucibleChannel` `0x141ce6510` |
| Boss action → vtable slot maps | `scripts/re/naming/boss_vtables.py`, `boss_full_vtables.py`, `boss_hash_vtables.py`, `boss_dedupe.py`, `boss_overrides.py` (+ `boss_overrides.json`) |
| The names they produced | `Agents/docs/protocol/address-index.md`, sections *Names from the 2026-12-02 boss-action vtable batch* and *… full sweep* |
| The monster component's class, pool, factory and vtable | `component.monster.1400689a0` — class `monsters-10.monster-component-slot-17-ret`, vtable `vt.1435ab250` |
| The monster side of the protocol docs | `Agents/docs/protocol/14-monster-packs.md` (500+ lines: data, spawning, room points, mods, Arakaali, ControlZone/Orion, Essence monolith), `10-chat-and-commands.md` §5 (`/spawn_mob`) |
| The monster rows of the address index | `Agents/docs/protocol/address-index.md` § *Monsters ([10](10-chat-and-commands.md) §5)* — 11 rows |
| The server's monster implementation | `Modules/Core/Game/Monster/` — 159 `.cs`; plus `Game/Combat/` (60) and `Game/Skill/` (185) |
| A coverage measure of the monster kit | `python -I scripts/re/monster_skill_coverage.py [--csv out.csv] [--no-cache]` (cache: `python -I scripts/re/monster_files_cache.py`, ~21,000 files) |
| The client's own `.ot`/`.otc` component model | `scripts/re/ot_components.py` — "merged component list per object type, as the client builds it from the .ot/.otc files", with the client's own addresses (the object-type constructor `0x141ec7c10`, the parser `0x14247c6a0`, the parent-first chain `0x14247cdd0`, the common pass `0x14247d050`, the slot-17 call `0x141ec4a40`) |
| Every variety's clips, contacts and events | `scripts/re/monster_contacts.py` → `data/monster-contacts.json` (cited in `11-skills.md` §: for every MonsterVarieties row, the clips its `.act` maps to every Animation.dat key, with the contact keyframe and the merged named clip events) |
| TakeHit, Emerge and death clips | `scripts/re/monster_takehit.py` → `data/monster-takehit.json` (cited in `11-skills.md`): the TakeHit clips, the Emerge clip, the death clips and their `unblock` event; "unblock" is 150 ms for most varieties, none for about 1,900 |
| Coverage across all 10,691 varieties | `scripts/re/monster_coverage.py` |
| Which animation a skill's action asks for | `scripts/re/action_animations.py` — reads it out of the client's code: the action classes register by name at `0x141947300`, a factory allocates `0x142c8cb50`, and the action's start (vtable `+0xf8`) asks for its animation one of four ways (`proj` `0x141ba58f0`, `attack` `0x141b58830`, `melee` `0x141c9b060`, `dataOr` `0x141b720e0`) |
| Contact keyframes for every character class | `scripts/re/anim_contacts.py` → `data/animation-contacts.json` |
| The boss life bar, for one boss | `12-quests.md` §6: `ZombieBoss.ot` extends `Metadata/Monsters/BossLifeBar`; its StateMachine states are `boss_life_bar`, `disable_life_bar`, `global_first_aggro`, then `aggro`; `on_state_boss_life_bar_1` calls `SetStaticLifeBarVisibilty(True)` |

---

## The method

Run everything from the reverse-engineering project's root (`F:\LocalExile-RE-Database`), and the
server commands from the server's root (`F:\local exile`).

### Phase 0 — the hole in the monster component

`component.monster.1400689a0` has **no deserializer symbol and no read sequence** in the database.
Every other actor component has both. This is the entry point into the client's monster object, and
it is the first thing to close.

```powershell
python -I scripts/re/naming/evidence.py 0x1400689a0 --lines 60
python -I -X utf8 scripts/re/static/idarun.py Client/Game.patched.exe scripts/re/naming/ida_disasm.py 0x1400689a0
```

Compare against the components that do have a sequence — `component.clientactor.140039540` and
`component.clientinternalactor.140089dd0` share one read sequence:

```
u32 · if … { bytes[var] } · u16 · u8 · if … { u8 → +0x230 · u8 · goto } · u32 · u32 → +0x274 · vcall [vt+0xa0](reader arg 1)
```

Question to answer: **does the monster component read the same shape as the actor component, and if
not, which field differs?** The monster component's vtable is `vt.1435ab250`; its slot 17 is the
`ret` the index already names (*Monster component (slot 17 `ret`)*).

### Phase 1 — monster skills (GrantedEffects)

This is the first of the four open questions, and it is the one the server is most visibly guessing
at: `BossKits.cs`, `MonsterSkills.cs` and `SkillCatalog.BuildMonsterProjectiles` are the server's
mirror of the client's rules, and the mirror has never been checked against the client.

The **extraction** is done — do not redo it:

* `python -I scripts/re/monster_skill_coverage.py --csv "$env:TEMP/monster-skill-coverage.csv"`
  prints, per variety and per category (campaign boss, map bar boss, league, ordinary, hand-scripted),
  the kit's usable / kept / dropped effects, the projectile and mortar effects with a release clip,
  where each projectile comes from, the combo parents and the shared states the `.ot`/`.otc` declare.
  The CSV (one row per variety) is already in the temp directory.
* `data/monster-contacts.json` holds every variety's clips, contact keyframes and merged clip events.
* `data/monster-takehit.json` holds the TakeHit, Emerge and death clips.

**Your work is to read that output and decide where the server's mirror diverges from it.** The
coverage tool's rules are a Python mirror of `SkillCatalog.BuildMonsterProjectiles`,
`BossKits.IsUsable` and `MonsterKits.IsExcludedOrdinaryEffect` — it compares the mirror with the
client's data, but it is not the server's own run (no BossSummons overrides, stance clips or kit
shaping), so **the gap between the report and `Modules/Core/Game/Monster/` is the work list.**

For each divergence: read the client's granted effects, confirm the rule in the client's own code
(`evidence.py <va>` prints the body, its strings, its callers and its callees — the callees are
usually already named, which is how the read becomes an interpretation), and write the rule down in
the order the client applies it, with the address that shows each step.

### Phase 2 — the boss life bar

`StateMachine boss_life_bar` is named in the open list; `12-quests.md` §6 is where the server's
current rule lives, and it already has the **one worked example**: `ZombieBoss.ot` extends
`Metadata/Monsters/BossLifeBar` (MonsterVarieties `BossHealthBar` set), its StateMachine shared
states are `boss_life_bar`, `disable_life_bar`, `global_first_aggro`, then `aggro`, and
`on_state_boss_life_bar_1` calls `SetStaticLifeBarVisibilty(True)`. `CannibalBossHailrake.ot`
extends `Cannibal` and has no `BossHealthBar`, so he has no big bar.

So the question is not "how does one boss's bar work" but **what the general rule is**: which
varieties get the bar (the `BossHealthBar` column plus a type extending `Metadata/Monsters/BossLifeBar`),
when it appears (the open list says once they aggro), and what the client does with the server's
life percentage.

The client's side is the StateMachine machinery, whose state names live in the client's own strings:
`client-vocabulary.tsv` (generated by `scripts/re/gen/client_vocabulary.py`) is where to look for
the family's vocabulary, and `scripts/re/naming/needle_map.py` gives back the descriptions that
published names replaced.

### Phase 3 — the 346 varieties with other components

Not every monster is a monster: some varieties carry an NPC, a ControlZone, a ControlZone's projector,
a name override. The client's own name is `wide-name whitelist callback: uses a Monster override or
entity name and invokes +0x50 on a match` at `0x14196bd50` — that is the whitelist the open list's
"other components" refers to.

Enumerate the varieties whose `.ot`/`.otc` declares a component other than the monster one, with
`scripts/re/ot_components.py --md <out.md> --json <out.json>` (it reports the merged component list
per object type the way the client builds it), and check each against the server's
`Modules/Core/Game/Monster/Mods/` and `MonsterEmerge.cs`.

For each: which component, what the client does with it, and whether the server creates it.

### Phase 4 — AI and combat

The client's monster AI is **not** in one address region: monsters use the same generic action and
effect machinery as everything else (`DeployAction`, the effect spawners, the ActionType registrar —
all in `0x141260000`–`0x141980000`). That is why "the monster cluster" is not a neighbourhood of
addresses, and why a search by address alone finds the action system instead.

Start from the **action** instead: a monster's actions are the `ActionType`s its kit grants, and the
`boss_overrides.json` map already ties action addresses to their vtable slots. For the ordinary
(non-boss) monsters, the same table has to be built from the `MonsterVarieties` rows.

Two tools read the action side out of the client's code, and both hand you the client's own
addresses:

* `scripts/re/action_animations.py` — which Animation.dat row a skill's action asks the actor's
  `.act` for: the action classes register by name at `0x141947300` (name in `rcx`, factory in `rdx`),
  a factory allocates at `0x142c8cb50` and installs the vtable, and the action's start (vtable
  `+0xf8`) asks for its animation one of four ways — `proj` `0x141ba58f0`, `attack` `0x141b58830`,
  `melee` `0x141c9b060`, `dataOr` `0x141b720e0`.
* `scripts/re/anim_contacts.py` → `data/animation-contacts.json` — the contact keyframe of every
  character class's animations, which is *when an attack lands and when a spell or arrow is
  released* (the Gateway reads it to release projectiles at the right moment of the cast).

Together they answer the question the server's `AttackTiming` / `SpellCastTiming` classes are
guessing at: the server's cast timing and the client's contact keyframe must agree, or the monster
hits before the projectile leaves.

The server's AI is `Modules/Core/Game/Monster/MonsterAiSystem.cs`, `MonsterAiCadence.cs`,
`MonsterStates.cs`, `MonsterCombos.cs`, `MonsterActions.cs`, `MonsterSpeedRoll.cs`,
`MonsterAilmentSystem.cs`. Its own comments cite live observations with dates (for example *"live
2026-11-18"*), so each claim in it is a hypothesis with a date attached — check those against the
client.

### Phase 5 — placement and density

The last open thread, and the one with the least client evidence today: the official allocation and
placement algorithms are unknown, the pack density is a guess, and the "no boss room" fallback is the
server's own invention.

The client's data is `Data/MonsterPacks.dat` (3,168 rows) and `Data/MonsterGroupEntries.dat` (939),
plus the room points the server reconstructs from a `-Walkmaps` capture. What the client does *with*
them is in the level/area code — `011-level-generation.md` already documents the generator's stages,
and the monster placement rides the same room-point machinery.

Two concrete questions: **what does the client do when a pack's room has no fit, and what decides
the count of members of a scattered pack?**

---

## The output contract

| What | Where | Form |
|---|---|---|
| A behaviour the client implements | `Agents/docs/protocol/14-monster-packs.md` (§ by subject), or `10-chat-and-commands.md` §5 | Prose with the address, the build, and what was read. The project's docs quote the code, the data and the live observation. |
| A finding about a boss or a mechanic | the same docs, or a new `Agents/docs/re/<name>.md` | A new file only for a real reverse-engineering finding, not for a restatement. |
| The monster's own vocabulary | `Agents/docs/re/client-vocabulary.tsv` (generated by `scripts/re/gen/client_vocabulary.py`) | Regenerate it; do not hand-edit. |
| A component, a class, a vtable | `Agents/docs/re/components.md` / `components.json` | Regenerate; the monster component's missing deserializer is a row in that table. |
| An address and its name | `Agents/docs/protocol/address-index.md` | A row is `\| address \| kind \| name \|`. **The name may not contain a `\|`** — the row is split on it, and the database then stores a name the index does not carry. |
| A proposed name | `scripts/re/proposals.json` (via the naming pipeline) | Never write the index by hand for a name you did not verify. |
| The database | rebuilt, never edited | `python -I scripts/re/re_db.py build` |

When a question is answered, **the open list is updated in the same change**. A finding that leaves
the "Open" section untouched will be re-opened by the next reader.

---

## Definition of done

A phase is done when:

1. the question it names has an answer, or an explicit *not-established* with the reason;
2. the answer is in a document, with the address and the build;
3. the document's open list no longer claims that question is open;
4. `python -I scripts/re/re_db.py build && python -I scripts/re/re_db.py check && python -I scripts/re/re_db.py golden`
   pass. **`golden` has seven pre-existing `server-*` failures** — the anchor line in
   `InstanceProtocol.cs` drifted; they are not yours and not a reason to stop, but a *new* golden
   failure is yours and must be fixed before the phase closes;
5. `python -I -X utf8 scripts/re/naming/audit_index.py` reports no empty-name row and no name
   carrying a pipe.

---

## Traps

These are the ones that cost real time in the 2026-12-02 waves. Each one is a trap here too.

**The monster code is not a region.** Searching the binary for "monster" lands in the action and
effect system, which monsters share with everything else. Start from an action, a `.ot` file or a
table row — not from an address range.

**A published name has eaten its description.** `needle_map.py` recovers it from the ledgers; without
it, a callee's name says less than its original description did.

**A rename orphans the proposal.** A proposal names a symbol, and a symbol's id is built from its
name. Change a name and the proposal points at a symbol that will not exist; the build refuses it.
`scripts/re/naming/prune_orphans.py` re-points such a proposal instead of dropping it.

**A golden question is a query.** A name that matches the pattern of a golden question's `like`
clause answers that question — even when it is about a different function. The gate caught exactly
this in the 2026-12-02 wave 4: a helper named after its caller, `player Inventories component
helper`, answered *"Which function reads the player's Inventories component?"* as well as the reader
did. Two failures in one name.

**Another agent may be writing.** Take the commit lock before touching the index, the proposals or
the database. A stale in-flight build that reads the index and writes `re.db` afterwards will undo a
correction made in between.

**A name that says "where" is not a name.** `at 0x1400689a0` is an address; the index holds addresses
already.

---

## Where the numbers came from

Measured on 2026-12-02 from `data/re.db` and `data/decomp.db` of the reverse-engineering project, and
from the server's `Modules/Core/` tree. The naming state at that moment: the index carried 187,541
named rows, the database 191,043 symbols, and 43,624 functions with a body were still unnamed — of
which 32,325 are under 128 bytes and are library code rather than gameplay.

The band coverage, for reference: 0–128 B 80.3% named, 128–512 B 80.8%, 512–2048 B 85.7%,
2048–8192 B 99.7%, 8192 B and up 100%. **The gameplay modules are named; what is missing here is
understanding, not names.**
