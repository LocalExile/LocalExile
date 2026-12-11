# Phase 2 - the boss life bar: working notes

The finding lives in `Agents/docs/re/boss-life-bar.md`. This file is the working record: what was
read, how, what came out, and what stayed open. Everything is the 3.29.3c release (build 327984).

## How the data was read

The client's `.ot` files are in its GGPK. They were extracted whole (13,032 files, 6 s) with the
project's own tool:

```powershell
cd F:\LocalExile-RE-Database
.\scripts\re\ggdump\bin\Release\net10.0\GgDump.exe Client Tools/re/out/otall extract "\.ot$" "\.otc$" 1
.\scripts\re\ggdump\bin\Release\net10.0\GgDump.exe Client out list "^metadata/monsters/.*\.ot$"   # 7,177 of them
.\scripts\re\ggdump\bin\Release\net10.0\GgDump.exe Client out list "\.otc$"                   # none
```

The cache holds **no `.otc` file at all** - the client ships none, so the "client companion" pass of
`scripts/re/ot_components.py` has nothing to read for these types.

Two traps cost time and are worth writing down:

1. **The GGPK index stores every path in lower case**; the tables keep the game's own case. Every
   lookup has to be case-insensitive.
2. **A variety's `.ot` is its `BaseMonsterTypeIndex`, not its `Id`.** `ZombieBossHillockNormal` (row
   1166) has `Id = Metadata/Monsters/ZombieBoss/ZombieBossHillockNormal` but
   `BaseMonsterTypeIndex = Metadata/Monsters/ZombieBoss/ZombieBoss`, and only the second has an `.ot`
   in the client. 9,129 of the 10,691 variety `Id`s have **no** `.ot` of their own.
3. **The `extends` chain is a graph.** `ZombieBoss.ot` extends `Metadata/Monsters/Monster` *and*
   `Metadata/Monsters/BossLifeBar`; a walk that follows only the first parent never reaches the bar.
   All 10,691 base types resolve (no missing `.ot`).

The scripts in this directory do the reading:

| script | what it does |
|---|---|
| `ot_lifebar_rule.py` | the `.ot` extends graph, the two declaring files, the state vocabulary, the cross-check with `MonsterVarieties` |
| `cross_check.py` | the server's own `object_type_shared_states` against the `.ot` files; the hand-scripted fights |
| `tables.py` | the numbers the finding quotes, and `lifebar-varieties.tsv` (all 10,691 rows with the two conditions) |
| `read_va.py` | read a qword/dword/bytes at a VA out of the client PE (for the vtables and the string addresses) |

## The numbers

| | count |
|---|---|
| `MonsterVarieties` rows | 10,691 |
| `BossHealthBar` = 1 | 185 |
| rows whose `.ot` chain has the `boss_life_bar` state | 248 (247 through `BossLifeBar.ot`, 1 through `BossBase.ot`) |
| both | **182** |
| state but no column | 66 |
| column but no state | 3 (`EelBossRiderFake` row 10584, `TrialMasterBossSlamApparition_` row 9058, `TrialMasterBossProjectileApparition` row 9059) |

The server's own `object_type_shared_states` table agrees: 217 types carry `boss_life_bar`, 216 carry
`global_first_aggro` (the one without is the `BossBase` type, which spells it `first_aggro`).

## The client's code, address by address

| address | what it is | evidence class |
|---|---|---|
| `0x141e42a90` | the StateMachine update reader (vtable `0x1435e5358` / `0x1435ab870` +0xa0, S→C `0x2bc`) | already named in the index |
| `0x14028b150` | the bar widget's constructor: loads `EnemyHealthBars/EnemyLifeBar`, the shield/poise/ward bars and five resistance icon triplets, and calls the frame-art applier | read-in-disassembler |
| `0x14028c970` | binds the owner: stores it at `+0x2d8`, resolves its Stats component and installs the captured-self callback at `+0x4b0` | read-in-disassembler |
| `0x14028ca20` | **adds** a monster to the bar: finds its row, or creates a 0x880-byte row when the monster has a Life component and is alive | read-in-disassembler |
| `0x14028cfa0` | removes the row whose `+0x850` pointer is the monster | read-in-disassembler |
| `0x14028d0a0` | sets a row's flag by its nested `+0x88` id; the container shows while any populated row is flagged | read-in-disassembler |
| `0x14028d130` | the renderer: up to **three** bars, and the fill ratio `row[+0x10] / (int *)(life + 0x1a4)` | read-in-disassembler |
| `0x14028f9b0` | applies the **StaticLifeBarStyle** row (frame left/middle/right + ornament) | read-in-disassembler |
| `0x1402c0570` | the bar's stat listener (ward / ward_broken / virtual_is_hidden_monster) - **proposed name, in `names.jsonl`** | read-in-disassembler |
| `0x1402c1e30` | the lambda that re-applies the frame when the entity's stats change | read-in-disassembler |
| `0x1402c1e40` | that lambda's copy constructor (its vtable is at `0x143060968`) | read-in-disassembler |
| `0x1402c0560` | RTTI getter: `UI::Controls::InGame::BossBarDisplay::AddEntity(Game::GameObject const&)` | read-in-disassembler |
| `0x1402c1e20` | RTTI getter: `UI::Controls::InGame::BossBarDisplay::SetClientInstanceSession(...)` | read-in-disassembler |
| `0x14181b800` | RTTI getter: `GEAL::_anon_F438FB6D::SetStaticLifeBarVisibilty(...)` - the client's own misspelling of "visibility" | read-in-disassembler |
| `0x143497d30` | the `SetStaticLifeBarVisibilty` name string, in the two script-name tables `0x14006a5f0` and `0x141ece040` | read-in-disassembler |
| `0x1444f4090` | that script function's RTTI descriptor - **0 references in `.text`**, so the body could not be found | read-in-disassembler |
| `0x14013e0d0` / `0x14013e140` | component lookup by interned key (the Life and the Stats component) | already named |
| `0x14225fe10`, `0x1402c0d60`, `0x1402beca0` | the **StaticLifeBarStyle** table loader, its request and its cache | already named |
| `0x14228feab` | the `MonsterVarieties_Row` table loader - where the `BossHealthBar` column would be read | read-in-disassembler (not traced to the field) |

## Disputes (for whoever maintains the index - these are **not** proposals)

The index owns the names; two of them do not match what the code does. The ingest tool refuses a
second name for an address the index already names, so they are written here instead:

* `0x14028ca20` - the index says *"Toggles the element's visibility"*. The body **adds** a monster to
  the bar: it looks for the row whose `+0x850` is that monster and, when there is none, builds a
  0x880-byte row and attaches it (only for a monster that has a Life component and is alive).
  `0x14028cfa0` is the matching *remove*, and the index already calls it one. A better name would be
  *"enemy health bar: adds a monster's row"*.
* `0x1402c1e30` - the index says *"uses the StaticLifeBarStyle table (33 calls)"*. It is the
  captured-self callback the bar installs on the monster's Stats component
  (`0x14028c970`); its body is `FUN_14028f9b0(*(this + 8), ...)`, i.e. it re-applies the frame art.
  A better name would be *"enemy health bar: stats-changed callback that re-applies the frame art"*.
* `0x14028b150` - the index says *"Enemy health bar constructor"*, and that is the project's own word
  for the widget; keep it. The widget is the one that draws the **static** boss bar (it loads the
  StaticLifeBarStyle frame), so "enemy health bar" and "static boss bar" are the same object under
  two names. Worth a sentence in the index so the next reader does not hunt for a second widget.

## What stayed not-established

* **Does the client read the `MonsterVarieties.BossHealthBar` column?** The `.ot` comment says the bar
  "also requires the checkbox in MonsterVarieties to be checked", but `BossHealthBar` is not a string
  in the binary (the client reads the column by index) and the code that consults it was not found.
  Missing: the `MonsterVarieties_Row` field map plus the reader, or a live test with a boss whose
  column is 0.
* **The body of the `SetStaticLifeBarVisibilty` script function.** GEAL script functions are
  registered by name at run time; the RTTI descriptor at `0x1444f4090` has 0 references in `.text`.
  Missing: the registration table, or a live hook on the script function.
* **What `global_first_aggro` is for.** Declared by `BossLifeBar.ot`, consumed by no `.ot` handler in
  this build.
* **The writer of the bar row's `+0x10` current-life field.** The renderer divides it by the maximum
  life and draws the ratio; the writer was not isolated.
* **`UI::Controls::InGame::BossBarDisplay`'s own vtable and the function that adds an entity to the
  strip.** The class exists (two RTTI getters); its methods were not traced.
* **`dont_hide_lifebar_on_unaggro` and `show_life_bar_when_in_range`** are described in the `.ot`
  comment but are **not** declared in `define_shared_state` in this build, so no server can set them.
  Whether they were states in an earlier build was not checked.
