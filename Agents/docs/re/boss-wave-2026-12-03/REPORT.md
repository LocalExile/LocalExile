# The client's monster and boss systems: what a granted effect becomes, when a boss's bar shows, when a monster's attack lands, and where monsters stand

The wave that answered the four open monster questions in
`Agents/docs/protocol/10-chat-and-commands.md` §7 and the five in
`Agents/docs/protocol/14-monster-packs.md` §4. Build **3.29.3c**, release, build 327984.

The brief that started it: [boss-and-monsters-brief.md](../boss-and-monsters-brief.md).

---

## What the wave produced

Five phases, five findings, five documents:

| phase | question | finding |
|---|---|---|
| 0+3 | the monster component's deserializer; the varieties with other components | [monster-components.md](../monster-components.md) |
| 1 | how a granted effect becomes an attack | [monster-skills.md](../monster-skills.md) |
| 2 | the boss life bar | [boss-life-bar.md](../boss-life-bar.md) |
| 4 | when a monster's attack lands | [monster-ai-and-combat.md](../monster-ai-and-combat.md) |
| 5 | placement, pack density, grounds | [monster-placement.md](../monster-placement.md) |

**28 names** published (21 new, 7 renames), and the two open lists rewritten.

---

## The four answers, in one line each

1. **Skills.** A granted effect becomes an attack **iff its `ActiveSkills` row names an ActionType the
   client registered** — and the registry key is the `ActionTypes` row's `HASH16`, which is
   `fold(FNV-1a(Id))`, verified on 1,351 of 1,351 rows. The server's mirror asks a different question
   ("is this effect typed as an attack?"), and the two disagree on **349 of 12,372** rows, touching
   **4,074 of 10,691** varieties. Six divergences, of which three are lost attacks: movement attacks
   dropped as "the walk" (324 effects / 929 varieties / 47 bosses), aura attacks dropped though the
   client's `CastAura*Damage` do damage (every Rogue Exile loses its archetype attack, and nothing in
   the server makes a hostile's Hatred hurt), and triggerable attacks dropped by the type test.
2. **The boss life bar.** A variety gets the big bar iff its `MonsterVarieties` row has
   `BossHealthBar` = 1 **and** its object type's `.ot` chain reaches a type declaring the
   `boss_life_bar` shared state — in this build exactly `Metadata/Monsters/BossLifeBar.ot` and
   `BossBase.ot`. Over the 10,691 rows: 182 have both, 66 the state without the column, 3 the column
   without the state. The bar is **one** proportional segment with a damage trail, not a row of
   segments.
3. **Combat.** A monster's action does not hit after N seconds: the client plays a **clip**, and the
   hit or the shot happens at a named animation event of that clip. The chain is action →
   Animation.dat row → ACT pool → clip → the clip's `contact` event → wall clock, and the last step
   goes through the track's rate, so **the contact's time is not in general
   `duration × contact/length`**. The melee path models this; the release path is linear, and in 29%
   of the (spell, release clip) pairs the cast time is longer than the clip.
4. **The varieties with other components.** The "346" does not reproduce. Measured: **6,181** varieties
   carry a non-base deserialized component, **321** a rare one, and **19** the server cannot serialize
   (SectorEvents 7, DelveLight 5, and 5 that are parse artefacts).

And the fifth phase's answer, which is the one that changes what the project is waiting for:

5. **Placement, pack density and grounds are not in the client.** The position arrives in the S→C
   `0x2bb` create message's entity header; the client's only use of `Data/MonsterPacks.dat` is to
   preload the packs' resources, and its string table names neither `MinCount` nor `MaxCount` nor
   `BossMonsterSpawnChance`. There is no ground-type grid either: `MonsterHeights` is a height
   bracket. **The official allocation and placement algorithms live in the official server, and the
   client is told their result** — so those open items are not a research debt, and no further client
   work will pay them off.

---

## Two numbers that were wrong, and why that matters

- **"The 346 varieties"** does not reproduce under any reading of the current data. The number has
  been in the open list since the November runs; it is now replaced by the measured three.
- **"The official algorithms remain unknown"** was true but misleading: it read as a debt. The
  honest statement is that the client was never given the algorithm.

A third, smaller one: the **Monster component's deserializer is a bare `ret`** — the component reads
nothing, and the database's blank deserializer cell is the schema generator's inclusion rule (a slot
17 that is a bare `ret` is omitted), not a missing reader. The monster's level arrives in the *type
path* (`"<variety Id>@<level>"`), and the shape the brief had assumed — the one in
`component.clientactor` — is the **Actor** component's, which every monster type carries.

---

## What the server should do about it

Ordered by what the client says is wrong, not by effort:

1. **Let the monster's movement attacks be attacks.** `BossKits.cs:155` drops every Movement-typed
   effect as "the walk, not a swing", but the client registers `LeapSlam`, `DashToTarget`,
   `ShieldCharge`, `FlickerStrike` and `BladeFlurry` as action classes. The same line drops the
   auras, and the client's `CastAuraColdDamage` / `Fire` / `Lightning` deal damage.
2. **Let the triggerable effects through the type test** (88 effects typed only `Triggerable`, plus
   37 `Multicastable/Triggerable` and 25 `Area/Triggerable`): the client registers `TriggerCascade`
   and `TriggerSpawners`.
3. **Fix the release path's timing**, or extract the slow span into the release table — 148
   projectile-pool clips carry a `slow_begin` that `monster_contact_clips` has no column for. Until
   then, the 5,873 of 20,552 pairs where the cast time outlasts the clip are timed by a fraction.
4. **Open the seven SectorEvents varieties** with one `AllowExtraFor` line per lineage — the component
   reads nothing, and `AllowExtraFor` is already called.
5. **Stop treating the placement parameters as pending client research.** They are ours: the server's
   density, rare chance and ground rule are calibrated or invented, and the docs should say which.
6. **Delete the dead arm** in `MonsterSkills.cs:393`: it tests `"WhirlingBlades"`, which is not an
   ActionTypes row (that skill's ActionType is `BladeFlurry`), so it can never fire.

---

## Two tooling faults the wave found, and the fix

**A proposal's evidence path is split on `:`.** `re_db_check.py` resolves it as
`SOURCE_REPO / str(evidence).split(":")[0]`, so an absolute Windows path
(`F:/local exile/Agents/docs/re/.../names.jsonl`) reads as `F` and the evidence looks gone — 22
false failures in one run. `promote_ledger.py` now writes the path relative to the repository, from
`Agents/` onward, and `scripts/re/naming/fix_evidence_paths.py` repairs the existing rows. Any agent
that writes a ledger in the server repository hits this, so it is worth a line in the skill.

**`ot_components.py`'s tokenizer strips `//` comments but not `/* */`.** That is why
`/*StateMachine` and `/*DiesAfterTime` appear as components: they are block-comment artefacts, and
they are the only two names outside the client's own 213-name type table across 10,679 merged object
types. `scripts/re/formats/objfile.py` handles them and sees no section there. The parser should be
fixed; the server's refusal of those five varieties is accidental.

---

## The gate

| | |
|---|---|
| index rows | 187,569 (0 empty-name rows, 0 names carrying a pipe) |
| database symbols | 191,068 |
| proposals | 178,291 |
| `re_db.py check` | the database agrees with its sources |
| `re_db.py golden` | 31/38 — the seven failures are the pre-existing `server-*` ones about `InstanceProtocol.cs`'s anchor lines, unchanged by this wave |

---

## Open questions and re-entry evidence

| ID | Unknown and implementation decision affected | Smallest followup evidence | Stop condition |
|---|---|---|---|
| M1 | The runtime behaviour of the NPC / ControlZone / SectorEvents components on a live monster. The read sequences are the static reading of the same thing; the server's component refusals are decided on them. | One live client with a monster that carries each of the three, and the server's log for the same creature. | The three components' runtime behaviour is recorded, or the server's refusal of them is documented as a server choice rather than a client rule. |
| M2 | The name behind the animation event id `0x9b8d`. The client's own hash gives `contact` = `0x1b8d`, and no name in the 1,189 extracted `.amd` event names (nor in the 1,548 cached `.amd` files) hashes to `0x9b8d`; the loader is not reachable from the binary's strings. | The `.amd` loader, found by the file name it opens rather than by a string in the client. | The event id is named, or the release path's clip timing is shown not to depend on it. |
| M3 | Whether the client enforces the `MonsterVarieties.BossHealthBar` column itself. The requirement is in the client's own `.ot` comment, but the column is read by index and its reader was not found. | The `MonsterVarieties_Row` field map, or a live boss whose column is 0. | The column's reader is found, or the column is documented as a server-side convention. |
| M4 | The official server's placement parameters: a pack's member count, the magic/rare chance, and the ground rule. They are not in the client — the position arrives in the `0x2bb` entity header — so they are the server's own parameters or a capture's. | One `-Walkmaps` capture of an area with a known pack, and the counts it produces. | The parameters are calibrated from a capture, or documented as the server's own with the capture that bounds them. |
| M5 | The Sirus storms' **judged** damage radius (the shockwaves' base radius). The drawn size is now known — the apparition's mesh bounding box is ±1500.5 world units = 138.05 cells half-extent — but the stat set 3638 carries only `summon_specific_monsters_radius_+% = -99` and no base radius, and varieties 3282-3285 have `ObjectSize` 0 ([sirus.md](../../game/sirus.md) §Still open). | The base radius stat the -99 multiplies, or one live storm whose damage edge is walked out against the cell grid. | The base radius is found in a stat set, or the damage edge is measured. |
| M6 | How long a Sirus storm lives, and how `base_actor_scale_+% = -80` combines with the Supporter's `ModelSizeMultiplier` 50. `DiesAfterTime {}` is empty and the two scale inputs are not shown to compose ([sirus.md](../../game/sirus.md) §Still open). | One live storm timed from spawn to fade, and the actor-scale path read for where the two multipliers meet. | The lifetime and the scale composition are measured or read, or documented as server-side. |
| M8 | How long the Sirus maze's walls stand. `meteor_maze_01` is 3500 ms and no row states a wall lifetime ([sirus.md](../../game/sirus.md) §Still open). | The wall entity's own duration field, or one live maze timed. | The lifetime is found, or documented as a server-side choice. |

### Answered since this wave

| ID | What was open | Answer | Evidence |
|---|---|---|---|
| M7 | Which variety Sirus's granted effect 3629 summons. | `alternate_minion` 611 is the **`Id` column** of `SummonedSpecificMonsters`, not its `_row`. Id 611 is row **594**, `MonsterVarietiesKey` **3284** `Metadata/Monsters/InvisibleFire/InvisibleFireOrionDeathZoneApparition`; row 595 is the stationary form. Reading 611 as a `_row` lands on the Crucible pylon (9864), which is how this was mis-recorded before. The stat set confirms it: 3638 carries `alternate_minion = 611`. | `read-in-build`, `client.db`: `GrantedEffects` 3629 → `ActiveSkills` 499 → `GrantedEffectStatSets` 3638 → `SummonedSpecificMonsters` 594 → `MonsterVarieties` 3284. |

---

## Claim audit

| Claim | State |
|---|---|
| A granted effect becomes an attack iff its `ActiveSkills` row names an ActionType the client registered. | established |
| The `ActionTypes` row's `HASH16` is the client's own action-registry key, `fold(FNV-1a(Id))` — verified on 1,351 of 1,351 rows. | established |
| The server's mirror and the client's registry disagree on 349 of the 12,372 GrantedEffects rows that have an ActiveSkills row, touching 4,074 of 10,691 varieties. | established |
| The client's movement actions (`LeapSlam`, `DashToTarget`, `ShieldCharge`, `FlickerStrike`) are registered action classes, so the server's "a movement skill is the walk" rule drops 324 effects across 929 varieties and 47 bosses. | established |
| The client's aura actions deal damage (`CastAuraColdDamage` and its fire and lightning siblings), so the server's rule drops every Rogue Exile's archetype attack and leaves nothing that makes a hostile's Hatred hurt. | established |
| A variety gets the big life bar iff its `MonsterVarieties` row has `BossHealthBar` = 1 **and** its object type's `.ot` chain reaches a type declaring the `boss_life_bar` state — `Metadata/Monsters/BossLifeBar.ot` or `BossBase.ot`. Over the 10,691 rows: 182 both, 66 state without the column, 3 column without the state. | established |
| The big life bar is one proportional segment with a damage trail drawn over the lost part, and the strip lays out at most three bars. | established |
| A monster's action does not hit after N seconds: the client plays a clip and the hit or the shot happens at a named animation event of that clip, through the track's rate — so the contact's time is not in general `duration × contact/length`. | established |
| The server's release path is linear (`contact/length × duration`) while the client's goes through the rate; in 5,873 of 20,552 (spell, release clip) pairs the cast time is longer than the clip. | established |
| The Monster component reads nothing: its slot 17 is a bare `ret`, and the database's blank deserializer cell is the schema generator's inclusion rule rather than a missing reader. | established |
| A monster's level arrives in the type path (`"<variety Id>@<level>"`), not in a component payload; the Monster component's factory fatals with "Creating monster with no level" when the type's level is zero. | established |
| A monster's position arrives in the S→C `0x2bb` create message's entity header, and the client indexes the object into its spatial grid at the position it was given. | established |
| The client never reads `MonsterPacks`' `MinCount`, `MaxCount` or `BossMonsterSpawnChance`; its only use of the table is to preload the packs' resources. | established |
| There is no ground-type grid in the client: `MonsterHeights` is a height bracket, and nothing maps a terrain cell to a monster ground. | established |
| The client's movement actions actually deal damage. | not established |
| The client enforces the `MonsterVarieties.BossHealthBar` column itself. | not established |
| The client's budget and the server's budget are the same quantity. | not established |
| The 346 varieties that carry a component other than the monster one. | rejected |
| The official allocation and placement algorithms are in the client. | rejected |

---

## Reproducible checks

| Evidence | What can be checked | What is not established |
|---|---|---|
| The action registry, `0x141947300` and the insert and lookup beside it | that `HASH16` equals `fold(FNV-1a(Id))` for every ActionTypes row, and that the registry is keyed by that 16-bit value | which effects the server may offer a monster; the client has no such rule |
| The Transitionable type, `0x141e46070`, `0x141e45bc0` and `0x1421c8c80` | that `num_states` sizes the transition records and that the component steps toward the server's target state | what the official server sends for a type with more than two states |
| The life bar's own `.ot` files, `Metadata/Monsters/BossLifeBar.ot` and `BossBase.ot` | which varieties' `.ot` chains reach a type declaring the `boss_life_bar` state | whether the client reads the `BossHealthBar` column itself |
| The animation clips' `.amd` `contact` events and the track's rate, `0x141b0d420` | the contact's offset within a clip, and that the wall clock goes through the rate rather than the fraction | the name behind the event id `0x9b8d` |
| The `0x2bb` create message's entity header, `0x1419c2590` | that a monster's position is a field of the message the server writes | what the official server's placement algorithm is |

---

## What this study did not cover

- The **runtime** behaviour of the NPC, ControlZone and SectorEvents components: the read sequences are
  the static reading of the same thing, and confirming them needs the client running.
- The name behind the animation event id `0x9b8d`, and the `.amd` loader that would give it.
- Whether the client enforces the `MonsterVarieties.BossHealthBar` column itself.
- The official server's placement parameters — a pack's member count, the magic/rare chance, the ground
  rule. The client was never given them.
- Whether the client's movement actions deal damage: the action classes' bodies were not read, so the
  classification divergence is proven but the missed attack is not.
- The server's kit ordering, cooldown groups and the CooldownGroup sentinel normalisation: the client
  plays what it is told, so there is no client counterpart to check them against.
- The name of the `.ot` chain's own reader for the `BossHealthBar` column, and `BossBarDisplay`'s vtable
  beyond its two RTTI getters.
