# The boss life bar: which monsters get it, when it appears, and what the client draws

The general rule behind `StateMachine boss_life_bar`, read out of the 3.29.3c client's own data
(`Metadata/Monsters/BossLifeBar.ot`, `Metadata/Monsters/BossBase.ot`) and its own code, and compared
with the server's mirror of it ([12](../../protocol/12-quests.md) §6, `Modules/Core/Game/Monster/`).

Everything below is the 3.29.3c release (build 327984). Evidence classes follow the database skill:
`read-in-build` (read in the client's own tables, `.ot` files or art), `read-in-disassembler` (read in
the client's instructions), `inferred-from-caller`, `not-established`.

## 1. The rule in one paragraph

A monster gets the big (static) life bar at the top of the screen when **both** hold:

* its `MonsterVarieties` row has the **`BossHealthBar` column set** (185 of the 10,691 rows), **and**
* its object type's `.ot` chain reaches a type that declares the **`boss_life_bar` shared state** and
  the handlers that drive the bar. In this build exactly two files declare that state:
  `Metadata/Monsters/BossLifeBar.ot` and `Metadata/Monsters/BossBase.ot`.

Neither half is optional, and the client says so in its own metadata. `BossLifeBar.ot` carries this
comment above the state list (`read-in-build`):

```
boss_life_bar - controls when to show the big life bar (also requires the checkbox in MonsterVarieties to be checked)
0: Life bar is hidden
1: Life bar is visible, will hide on death
```

The two halves line up like this over the whole table (`read-in-build`, 13,032 `.ot` files extracted
from the client's GGPK and every `MonsterVarieties` row):

| | `BossHealthBar` = 1 | `BossHealthBar` = 0 |
|---|---|---|
| `.ot` chain has the `boss_life_bar` state | **182** rows | 66 rows |
| `.ot` chain has no such state | **3** rows | 10,440 rows |

The three rows in the top-left cell of the "no state" column are the ones to know about:

| row | variety | why |
|---|---|---|
| 10486 | `Metadata/Monsters/Breach/WildBreachBoss` | reaches `Metadata/Monsters/BossBase`, not `BossLifeBar` — `BossBase.ot` declares the same `boss_life_bar` state **and** the same handlers, so this boss still gets the bar |
| 10584 | `Metadata/Monsters/DeepwaterLeague/EelBossRiderFake` | `.ot` chain is `… > Metadata/Monsters/Monster` only |
| 9058 / 9059 | `Metadata/Monsters/LeagueUltimatum/TrialMaster/TrialMasterBossSlamApparition_`, `…TrialMasterBossProjectileApparition` | `.ot` chain is `… > Metadata/Monsters/Monster` only |

The last three have the column set but **no state to set**: their type never inherits
`BossLifeBar.ot`, so `boss_life_bar` does not exist on them and there is no handler to run. They are
apparitions, not bars.

The 66 rows in the other corner (the state exists, the column does not) never get the big bar: they
keep the overhead (mini) bar. `CannibalBossHailrake` is one of them, which is why
[12](../../protocol/12-quests.md) §6 records "his row has no `BossHealthBar`: no big life bar".

**A trap worth naming.** The variety's `.ot` is **not** the variety's own `Id`. `ZombieBossHillockNormal`
is variety row 1166 with `Id = Metadata/Monsters/ZombieBoss/ZombieBossHillockNormal`, but its object
type is the row's **`BaseMonsterTypeIndex` = `Metadata/Monsters/ZombieBoss/ZombieBoss`**, and it is that
file (`ZombieBoss.ot`, `extends "Metadata/Monsters/Monster"` + `extends "Metadata/Monsters/BossLifeBar"`)
that carries the bar. A variety's `Id` often has no `.ot` of its own at all - the GGPK holds 13,032
`.ot` files, and only 10,691 of them are variety base types. The `extends` chain is a **graph**, not a
list: a type may extend more than one parent, and only a walk over *all* parents reaches
`BossLifeBar` (e.g. `ZombieBoss.ot` extends `Monster` **and** `BossLifeBar`; following only the first
parent misses the bar).

## 2. When it appears

The whole rule is in the two declaring files, and it is short (`read-in-build`):

```
// Metadata/Monsters/BossLifeBar.ot  (and the same three handlers in Metadata/Monsters/BossBase.ot)
on_state_boss_life_bar_1  = { IfAlive( { SetStaticLifeBarVisibilty( True  ); } ); }
on_state_disable_life_bar_0 = { IfAlive( { SetStaticLifeBarVisibilty( True  ); } ); }
on_state_disable_life_bar_1 = { IfAlive( { SetStaticLifeBarVisibilty( False ); } ); }
```

and, for a monster that is *created* with the state already set:

```
on_construction_complete = { Delay( 0.01, { IfState( boss_life_bar, 1,
    { IfState( disable_life_bar, 0, { IfAlive( { SetStaticLifeBarVisibilty( True ); } ); } ); } ); } ); }
```

So the bar is shown when **all four** hold: `boss_life_bar` = 1, `disable_life_bar` = 0, the monster is
alive, and (for the construction path) 10 ms after the monster exists. It is hidden again when
`disable_life_bar` goes to 1, and it "will hide on death" (the `.ot` comment).

Three more things live in those files and are part of the rule:

* `Render { hide_mini_life_bar = false }` in `BossLifeBar.ot` (`true` in `BossBase.ot`): the comment
  says "every boss that inherits this uses the static life bar, so doesn't need a mini one". The
  overhead bar is suppressed by the client's own `Render` block, not by a stat.
* `global_first_aggro` is a shared state of `BossLifeBar.ot`. **`BossBase.ot` declares `first_aggro`
  instead** - a different name for the same idea. No `.ot` in this build has an
  `on_state_global_first_aggro` handler (`read-in-build`, all 13,032 files searched), so setting it
  has no client-side effect beyond being a state value.
* `dont_hide_lifebar_on_unaggro` and `show_life_bar_when_in_range` are described in the `.ot` comment
  block but are **not** in `define_shared_state` in this build, so no server can set them.

The StateMachine machinery that carries the state to the client is already named: the update reader
`0x141e42a90` (vtable `0x1435e5358` / `0x1435ab870` +0xa0, S→C `0x2bc`) re-reads the creation blob's
states and timers and runs a state's events when the value changed.

**`SetStaticLifeBarVisibilty` is the client's own spelling** (the typo is theirs). It is a GEAL script
function: the RTTI descriptor getter at `0x14181b800` returns
`GEAL::_anon_F438FB6D::SetStaticLifeBarVisibilty(Utility::StackVector<Utility::Range<GEAL::ScriptToken_const*___ptr64>_const&___ptr64>)`
(`read-in-disassembler`), and the name string sits at `0x143497d30` in the two script-name tables
`0x14006a5f0` and `0x141ece040`.

## 3. What the client does with the server's life percentage

The bar is fed by the monster's **Life component**, not by a bar-specific message. The client's bar
keeps one 0x880-byte row per monster; the row holds the monster pointer at `+0x850` and the cached
current life as a float at `+0x10`. The status-strip renderer `0x14028d130` resolves the monster's Life
component (component lookup by interned key, `0x14013e0d0`) and computes the fill as

```
fVar30 = *(float *)(row + 0x10) / (float)*(int *)(life + 0x1a4);   // current life / maximum life
```

(`read-in-disassembler`; the int at `Life` + `0x1a4` is the maximum life).

**How many segments: one.** The fill is a single proportional sprite whose width is
`total width × ratio`. When the ratio drops below `0.99` the client draws a *second* sprite over the
**lost** portion of the bar, with an alpha proportional to the missing fraction - that is the damage
trail, not a set of life sub-segments. The strip lays out **at most three** such bars at once
(`uVar27 = min(count, 3)` in `0x14028d130`), so the top-of-screen strip can show three bosses, each
with one life bar.

The bar's frame art is chosen by the **StaticLifeBarStyle** table (3 rows: `Unique`, `MtxBeastman`,
`MtxNethermancer`; columns `FrameLeftArt`, `FrameMiddleArt`, `FrameRightArt`, `BossOrnamentArt`),
applied by `0x14028f9b0`; the divider art is
`Art/2DArt/UIImages/InGame/EnemyHealthBars/ActBossHealthDivider` (`read-in-build` /
`read-in-disassembler`).

The bar also listens for three stats of the monster (`read-in-disassembler`, the listener at
`0x1402c0570`, right after the `BossBarDisplay::AddEntity` RTTI getter at `0x1402c0560`):

| stat id | name | what the bar does with it |
|---|---|---|
| 14544 (`0x38d0`) | `ward` | row `+0xd` = "has ward" (the value is tested against 0) |
| 14548 (`0x38d4`) | `ward_broken` | row `+0xf` = the broken flag |
| 22992 (`0x59d0`) | `virtual_is_hidden_monster` | row `+0xe` = the hidden flag |

Any other stat change marks the row dirty (`+0x7a8`) and re-reads the monster's name.

## 4. Where the server's rule differs

The server's rule ([12](../../protocol/12-quests.md) §6, `Combat.cs` `ShowBossLifeBar` /
`BossLifeBarRecord`, `Monsters.cs`, `BossKits.cs`):

> a boss whose variety has the big life bar (`MonsterVarieties` `BossHealthBar`) shows it at the top of
> the screen once it aggroes: its StateMachine's `boss_life_bar` and `aggro` go to 1.

1. **The conjunction is right, and the two halves are the client's two halves.** The server checks
   `BossHealthBar == true` **and** that the variety's StateMachine contains a state named
   `boss_life_bar` (`Monsters.cs:1334`, `Act6To8Encounters.cs:162`). Because the state exists **iff**
   the type inherits `BossLifeBar.ot` or `BossBase.ot`, and the server's `object_type_shared_states`
   table is the merged shared-state list of exactly those `.ot` chains (217 types carry
   `boss_life_bar`, 216 carry `global_first_aggro` - the one without is the `BossBase` type), the two
   rules agree. **No divergence here.**
2. **`disable_life_bar` is the client's second switch and the generic server path never sends it.**
   The client needs `disable_life_bar` = 0 to show the bar and = 1 to hide it; `ShowBossLifeBar` only
   sets `boss_life_bar` and `aggro`, so the state stays at its default (0 - neither declaring file
   gives it a default value). The server uses `disable_life_bar` only in the hand-scripted fights
   (`DoedreSewers.cs`, `Sirus.cs`, `KitavaActFive.cs`, `KitavaActTen.cs`). **Divergence of coverage,
   not of behaviour** - but any new fight that wants to hide the bar must use the same pair.
3. **`aggro` is not a life-bar state.** `ZombieBoss.ot` declares `define_shared_state = "aggro;"` and
   its `on_state_aggro_1` plays `ZombieBossAggro.ao` - that is the boss's own aggro effect, not the
   bar. The server's `ShowBossLifeBar` sets it together with `boss_life_bar` because the two always
   happen together; the client does not need it for the bar.
4. **The server sends `global_first_aggro`, which no handler consumes.** `AdmiralValeriusController.cs:410`,
   `BanditLordController.cs:408` and `BlackKnightController.cs:485` send it. The state exists on their
   types (all three Kalguur bosses with `BossHealthBar` = 1 - rows 10338, 10339, 10340 - inherit
   `BossLifeBar.ot`, which declares it), but **no `.ot` in the client has an `on_state_global_first_aggro`
   handler**, so on the client it changes nothing. `BossBase.ot` spells the same idea `first_aggro`,
   and the server never sends that one.
5. **The `MonsterVarieties` column is only a *server-side* gate in the server's own mirror.** The
   client's own metadata says the bar "also requires the checkbox in MonsterVarieties to be checked",
   but the client does not read that column: `BossHealthBar` is not a string in the binary (the client
   reads the column by index), and I did not find the code that consults it. **Whether the client
   enforces the column itself is `not-established`** - see below. If it does, then the server's rule
   and the client's agree completely; if it does not, the column is a pure server-side convention and
   the server is free to show the bar for a variety whose row says 0.

## 5. What stayed not-established

* **Does the client enforce the `MonsterVarieties.BossHealthBar` column?** The requirement is stated
  in the client's own `.ot` comment, but the code that reads the column was not found: the column is
  read by index, `BossHealthBar` does not appear as a string in the binary, and the client's monster
  creation path (`MonsterVarieties` table reader `0x14228feab`, the "Missing MonsterVarieties row"
  string's user `0x141e78864`) was not traced to the field read. **Missing evidence:** the
  `MonsterVarieties_Row` field map and the code that reads the column, or a live test with a boss whose
  column is 0.
* **The body of the `SetStaticLifeBarVisibilty` script function.** GEAL script functions are
  registered by name at run time; the RTTI descriptor at `0x1444f4090` has **0** references in
  `.text`, so the implementation could not be located from the name. What the `.ot` handlers show is
  the *call*, not the body.
* **What `global_first_aggro` is for.** The state is declared by `BossLifeBar.ot` and consumed by no
  `.ot` handler in this build; it may be a server-side-only state (the official server may read it)
  or a hook that only other builds use.
* **The `+0x10` current-life field of the bar row.** The renderer divides it by the maximum life and
  draws the ratio, but the code that *writes* it was not isolated (the stat listener at `0x1402c0570`
  writes ward, ward-broken and hidden flags, and marks the row dirty for everything else).
* **The client's "boss bar" UI container.** `UI::Controls::InGame::BossBarDisplay::AddEntity`
  (RTTI getter `0x1402c0560`) and `::SetClientInstanceSession` (`0x1402c1e20`) exist, but the class's
  own vtable and the function that adds the entity to the strip were not traced; the evidence above
  is about the bar widget (`0x14028b150` and its rows), which is what the state handlers drive.

## Reproducing this

The `.ot` files come out of the client's GGPK; nothing in the repository is needed but the client
itself:

```powershell
cd F:\LocalExile-RE-Database
.\scripts\re\ggdump\bin\Release\net10.0\GgDump.exe Client Tools/re/out/otall extract "\.ot$" "\.otc$" 1
python -I "F:/local exile/Agents/docs/re/boss-wave-2026-12-03/phase2-life-bar/ot_lifebar_rule.py"
python -I "F:/local exile/Agents/docs/re/boss-wave-2026-12-03/phase2-life-bar/tables.py"
```

`lifebar-varieties.tsv` in that directory has every one of the 10,691 rows with the two conditions.
