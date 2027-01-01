# Saves

How the servers keep player progress: what is saved, where, and how a change is written so that nothing is lost.

## What is saved, and where

Player progress is in two SQLite files under `data/` (git-ignored), built from `sql/` by the servers
([databases](dev/databases.md)) and shared by the Gateway, Auth and the dev host: `data/auth.db` (accounts;
`Game_AUTH_DB`) and `data/characters.db` (everything else below; `Game_CHARACTERS_DB`). A connection opens
`characters.db` with `auth.db` attached, so the rows written together (a deleted character and its save set aside) are in
one file. A `data/saves.db` from before the split is moved over once, after a copy, by the first server
to start ([databases](dev/databases.md)).

| What | Table | Code |
|---|---|---|
| A character's progress: experience, passives, refund and extra passive points, waypoints, visited areas, quest flags, vitals, the selected hideout, Pantheon, stance | `character_saves`, one row per character | `CharacterSaves` (Gateway) |
| Its maps: inventories it has, skill bar, mastery effects, cosmetics, hideout placements and monster statues, tattoos, module data, the opening tutorial, the main ascendancy (identity, nodes, tier awards) | `character_inventories`, `character_skill_bar`, `character_masteries`, `character_cosmetics`, `character_skill_cosmetics`, `character_hideout_placements`, `character_monster_statues`, `character_tattoos`, `character_tattoo_keystones`, `character_module_data`, `character_tutorials`, `character_ascendancies` | `CharacterSaves` (Gateway) |
| An account stash's header: last tab, next stash item id, gold, the league quest flags its characters set (a Trial of Ascendancy's); its tabs (name, type, colour); module data | `stash_saves`, one row per account and league; `stash_tab_headers`; `stash_module_data` | `AccountStash` (Gateway) |
| Every saved item: a character's (every inventory row, the cursor, the start weapon still on the ground, the tutorial gems) and a stash tab's, with the gems in its sockets and its mods | `items` (`character` or `stash`, `inventory`, `role`, `parent`), `item_mods` | `SaveRows`, `PlayerInventories`, `AccountStash` (Gateway) |
| Accounts (`auth.db`) | `accounts` | `SqliteAccountStore` (Auth, Host) |
| Characters of an account: class, league, level (a copy for the character list), last town, portrait, a Hardcore death | `account_characters` | `SqliteAccountStore` (Auth, Host) |
| Deleted characters' saves, for recovery by hand | `character_saves` rows with `deleted_utc` | `SqliteAccountStore.DeleteCharacter` |

A save is rows and columns, readable with any SQLite browser; `SaveRows` (Gateway) maps them to the records the code
uses. A list of plain values (passive ids, quest flags, an item's links) is a JSON array column. A save field this build
doesn't know (a newer build wrote it) is kept as it is by the next write, in the `unknown` column of its record: an older
build drops an item field it doesn't know, such as `Influences`, when it saves that item.

Names in these tables are `NOCASE`, which folds only ASCII A-Z: "Éva" and "éva" are two characters. What is kept in
memory by name and decides which save is read or written compares names with `Saves.SaveNames`, not
`OrdinalIgnoreCase`. `AccountService` refuses a new character name equal to another character's under
`OrdinalIgnoreCase`, and the same for accounts; adding a row to the store directly does not. A name typed for someone
online goes through `Saves.TypedName` first, which allows any case unless that could mean the wrong one of such a pair.

Before the save tables, each save was one JSON row (`characters`, `stashes` with `stash_tabs`, `deleted_characters`,
the character list in what is now `account_characters_json`). The first Gateway start with them copies the database
(`characters.db.backup-<time>`), moves every save over, reads each one back and stops with nothing changed if one does
not come back the same (`SaveRows.Migrate`, meta key `relational_saves`). The JSON tables are kept as they were, unread. Nothing is cached across processes: Auth and the host read and write
the database directly, and a write waits for another process's transaction to end.

Game data (settings, catalogues, drop tables, client tables) is not in these files: it is in `world.db` and
`client.db` ([databases](dev/databases.md)).

Saved items include their raw `DefenceBaseRoll`, shared by armour, evasion and Energy Shield.
Ordinary rolls are 0 through 31; raw 32 preserves the native special minimum-base state.
Character inventories, socketed items, deferred starter items and shared stash tabs use the same conversion.
Old items without the field load as zero, retaining their previous minimum bases without a migration or reroll.
Loading passes the saved value explicitly to the item factory instead of drawing a new base roll.

Not saved, on purpose, as in the real game: monsters, dead monsters, items on the ground and an opened map's portals
belong to their area instance, in memory. They last while the instance does (across logouts and disconnects) and are gone
when it expires or the Gateway restarts.

## How a change is saved

During an area session, the Gateway buffers changes to the character and personal stash until a session save.
A trade involving another player or a shared stash commits the affected accounts' earlier buffered changes in the same
SQLite transaction. Recording a Hardcore death also commits the character and personal stash before the death screen.
The database runs with a write-ahead log and `synchronous=FULL`: a
committed transaction survives a crash or a power cut, and one that did not commit leaves nothing behind. A commit costs
about 0.04 ms for a 20 KB save and 0.5 ms for 400 KB on an NVMe drive (2026-10-20); these changes come at the speed of
the player's clicks.

A change that touches more than one save, or one save more than once, runs in one transaction, so all of it is saved or
none of it is. An item is never lost between its two places, nor counted in both:

| Change | In one transaction (`ItemMoves`, `Modules/Core/Game/Item/ItemMoves.cs`) |
|---|---|
| Stash → cursor (C→S 0x28), stash → inventory (0xe3, a stack onto the inventory's stacks) | out of the tab (or what doesn't fit stays), the last tab, onto the cursor / into the inventory |
| Inventory → stash (0xe0 into the shown tab, 0xe1 into the item's affinity tab) | out of the inventory (or what doesn't fit stays), into the tab (a stack onto its stacks, a slotted tab into the item's slot), the last tab |
| Held item into a tab (0x2a): merge, Shift-place one, swap | the tab's stack or item, the cursor |
| Split a tab's stack (0x7c) | the tab's stack, the split-off part on the cursor |
| Buy from an NPC (0x88, Ctrl + click 0x8a) | the price off the inventory's stacks and then the stash's, the item in |
| Sell to an NPC (Accept) | the offered items out, the reward in |
| Scroll of Wisdom on an item (0x71) | one scroll off its stack, the item identified |
| Orb of Regret (0x58) | one orb off its stack, the refund point |
| Gold respec, passive changes | the gold, the passives, their mastery effects, the refund points |
| Old per-character gold → the account (login) | the stash's gold, the character save letting go of it |
| Map device Activate | every slot's item |
| Delete a character (Auth) | the character out, its save set aside |

Main ascendancy changes save the identity, allocated nodes and idempotent tier awards with any ordinary/mastery
changes and refund payment in one transaction (`CharacterSaves.SetMainAscendancy`).
A snapshot comparison rejects an old area's attempt to replace a newer passive state.
`ChangeMainAscendancy` applies awards/selection to the latest saved state.
Unknown nested ascendancy fields are kept, and incompatible identities/graphs are refused without dropping progress.
The Descendancy row (the second ascendancy layer) saves as one byte beside it, written by `CharacterSaves.SetDescendancy`,
together with its allocated `DescendancyNodes`; 0 is none and a cleared row drops the layer's nodes.
The production Phrecia compatibility gate runs before inventory loading or save normalization.
Level candidates are rechecked against the current passive snapshot before applying, even when no trim was planned.
Allocations/refunds and level trims hold the connection lock through validation, saving and runtime publication.
The durable snapshot comparison still rejects changes from stale connections, and failed saves publish nothing.
Network sends occur after releasing that lock; `0x33` samples one current tree only after entering the cipher send gate.

A stash change writes the stash's header and only the tab it changed: a click in one tab doesn't rewrite every tab.

When a save fails (a full disk, a database another program holds too long), the database rolls the whole transaction
back, the objects it changed in memory are dropped and loaded again from the database on their next use (a dropped copy
refuses any further change), and the error closes the connection. The next login finds everything as last saved. A pickup
from the ground whose save fails puts the item back on the ground.

The Gateway is a single-player server: one player plays at a time, and each connection's messages are handled in order.
A transaction holds the database's lock from its first change to its commit, so no other save lands in between.

## Experience and flask charges: saved at the checkpoint

Kills come by the hundred per second, and a committed write per kill would queue the Gateway behind the disk. So
experience and flask charges (gained and spent) are kept in memory and saved at the next save checkpoint
(`Program.SaveCheckpointInterval`: 45 s, `Game_SAVE_CHECKPOINT_SECONDS` sets it and 0 turns it off), when the
connection ends (a logout, an area change, a client crash), when the Gateway stops, and with any inventory save (an item
move carries them along). Experience is also saved at a level-up (at once, before the account hears of it). A feature
that only flushes the session (`Saves.FlushSession`) writes what is already in the character's save, not these. When an
inventory save fails, the dropped copy takes its unsaved charges with it: flasks go back to their last saved charges.

An item change goes into the character's save at once (except the Legion crystal's charge, saved like the flask
charges). While the character is in an area that save is itself kept in memory (`Saves.PinSession`) and written to the
database at the same checkpoint or exit, or by a feature's flush. A crash or a power cut loses at most what came after
the last of these.

The experience total in memory is the character's, shared by its connections, not a connection's copy: kills from
projectiles or Righteous Fire and an older connection still finishing during an area change all add to it, and none
writes an older total over a newer one. Quest flags, waypoints and visited areas are saved at once as changes to the
saved ones (added or taken away), for the same reason. A deleted character's unsaved experience is dropped, never given to
a new character of its name.

The character's level comes from its saved experience (`CharacterSaves.LevelOf`). The account's level is a copy for the
character list; when a level-up's update to Auth fails, the next login corrects it (`set_level`). Only Auth writes the
last town.
Automatic XP events use current character XP rather than the target captured when a gain began.
An old-area gain cannot prevent another connection from reconciling its own level, including a pending level reset.
XP-driven level changes read, validate and trim the current saved passive tree in one transaction.
Runtime publication follows commit, retaining another area's paid refunds and completed level trims.
Ordinary allocation and refund requests still compare their original snapshot and reject stale writes.
Extra-point grants add to the current saved total and commit before updating runtime under the connection lock.
Concurrent XP publication cannot discard an in-flight grant, and a failed grant publishes no points.
Their runtime target and queued XP packet come from current experience, never a level captured before an await.
Auth updates serialize per character and recheck current XP after replies, including gains, controls and login repair.
An in-flight obsolete request is corrected before releasing that gate; its answer never applies a runtime level.
Explicit level controls save local XP first and report account-sync failure separately, retaining login repair.
XP flushes also sample the waiting XP inside their write transaction so a queued flush cannot restore a pre-reset value.

## The sell window

As in 3.29, an item offered to an NPC moves to the sell window but keeps its inventory cell: the client shows a greyed
imprint with the item's size and collision, and nothing else can take that cell or move or use the item
(`PlayerInventories.Offer`). An item offered from the cursor waits in the cell it was picked up from (or the first free
one), saved there. The client is not told the item left its inventory (its imprint is the client's to draw). Cancel, closing the window, a disconnect or a crash end the sale with every item where it was; the
offer itself is only in memory, so the save already has every item in its cell. Accept takes the offered items and puts
the reward in, in one save; the offered items' cells free up first, so the reward nearly always fits. When it doesn't,
nothing changes and the window stays open ("Not enough room in your inventory.").

## Loads that stop instead of losing

- A row that isn't a save (broken JSON, `null`) throws `UnreadableSaveException`: the login or the change stops and the
  row stays as it is. Starting the character or stash over would write over it.
- A saved item, socketed gem or mod the game data doesn't know (tables missing or not extracted) throws
  `UnknownSavedItemException`, and so do saved passives without the passive tree: the login stops and the save stays.
  Dropping them would lose them at the next save. Extract the game data (`scripts/dev/extract-data.ps1`) and log in
  again.
- Area admission validates the saved ascendancy and ordinary graph read-only before loading inventories or a start kit.
  Existing items must then load successfully before gold migration, passive normalization, town flask refill or offer cancel.
  A refused admission also skips the disconnect save flush, preserving the original saved JSON and unknown item fields.
- Loading a character normally writes nothing; a new character's start kit is saved at once.
  A valid ordinary tree exceeding a reduced development level's budget is normalized only after graph validation,
  with its retained ascendancy state protected by the same atomic passive snapshot comparison.
- A ticket Auth can't resolve is refused, instead of playing the session under another save.

## Saves from before the database

On its first start with the database, the Gateway imports `data/saves/*.json` and `data/stashes/*.json`, and Auth (or the
host) imports `data/accounts.json` (`Game_DEV_DB`), each in one transaction; the files are renamed to `*.imported` (kept,
never read again). A file that can't be read stops the import and the server, so no account or character starts over;
fix or remove that file and start again. `data/saves/deleted/` is not imported. An imported stash keeps its items in its
header until its first save, which gives every tab its row.

## Tests

In the Core tests, `SqliteAccountStoreTests` (accounts, deletion with its save, the import), `JsonAccountStoreTests`
and `SaveFilesTests`; in the Gateway tests, `LeagueQuestFlagSaveTests` (league quest flags per account and league).
