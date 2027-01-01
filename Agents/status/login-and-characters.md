# Status: Login, characters and saves

Part of [Status](../Status.md); what to build next in this area is in
[Roadmap](../Roadmap.md).

## Works (verified with the real client)

- Character selection reads the saved main ascendancy for its class byte and preserves portrait cosmetics;
  the native client shows the correct portraits and names for all 21 normal ascendancies across seven base classes.

- Remember Password now returns and verifies the official client's 32-byte saved-login credential in account login
  0x03 / result 0x04.
  It survives server restarts, is device/account-bound and is invalidated by changing the password.
  Covered by protocol/session tests and confirmed working by the user in the real client.
  See [01](../docs/protocol/01-login.md).
- Login: custom TCP, Diffie-Hellman + DSA-signed server key + Salsa20, account login, character list, Play.
  Code: `GameServer.Auth`, `GameServer.Core/Protocol/Login`.
  Docs: [01](../docs/protocol/01-login.md), [re/008](../docs/re/008-login-handshake.md),
  [re/009](../docs/re/009-login-messages.md).
- Saving characters: items, equipment, sockets and the skill bar per character in `data/characters.db` (a new bar: the
  default attack on the left mouse button, new gem skills into available slots, preserving manual clears, right mouse button first);
  the bar is restored with S→C 0x53 after login and area changes (binds are C→S 0x4e).
  Code: `CharacterSaves.cs`, `PlayerInventories.cs`, Gateway.
  Docs: [11](../docs/protocol/11-skills.md) §11, [13](../docs/protocol/13-items.md) §7.
- Playable logins start next to the last town's waypoint (after logging out, Exit to Character Selection,
  a crash, a restart or a disconnect while dead);
  Auth records the town when a town ticket resolves (`Character.LastTown` in `data/characters.db`).
  Code: Auth (`InstanceDirectory`), `WorldAreaTowns.cs`.
  Docs: [09](../docs/protocol/09-area-change.md) §4.
- Leagues and character creation: Standard and the league modules' (Allflame, Ruthless) with their variants on the create
  screen (S→C 0x1b), 24 character slots, any class in any league (C→S 0x12 → 0x15, 0x13), straight into the game;
  the league under the area name in game (0x1d); the hardcore death screen from the character's league;
  `Game_LEAGUES`; leagues and modes a user turns off (`data/disabled-leagues.json`).
  Code: `LeagueCatalog.cs`, `LoginServerSession.cs`, Auth, Gateway.
  Docs: [01](../docs/protocol/01-login.md) §7.
- Characters whose names differ only by case outside A-Z keep separate saves, items and progress; a new name like that
  is refused.
  Docs: [saves](../docs/saves.md).
- Character deletion on the character screen (C→S 0x0c → new list 0x15 + result 0x0d);
  the save is set aside in `data/characters.db` (`character_saves.deleted_utc`).
  Code: `LoginServerSession`, Auth.
  Docs: [01](../docs/protocol/01-login.md) §5.
- Every class in game: the Characters.dat row's object type and model, class byte, attributes, unarmed attack and
  start kit (weapon with two linked white sockets, gems); verified with a Templar, the weapon on the ground and the
  saved gems also with a Ranger and a Shadow.
  Code: Gateway (`SkillCatalog.cs`, `PlayerInventories.cs`).
  Docs: [01](../docs/protocol/01-login.md) §7, [04](../docs/protocol/04-player-entity.md).
- Exit to character selection: Esc → "Exit to Character Selection" and the hardcore death screen's Exit (C→S 0x153);
  the Gateway closes the instance connection and the client returns to the character list on the same login
  connection; playable characters can enter again.
  Code: Gateway.
  Docs: [09](../docs/protocol/09-area-change.md) §6.
- Item filters added to `My Games\Path of Exile` appear without a restart: login 0x04's data carries the account name,
  so opening Options fetches the online filter list (from GGG's `web.poecdn.com`) and then rescans the folder.
  Code: `LoginServerSession.cs`.
  Docs: [01](../docs/protocol/01-login.md) §4.

## Partly working

- Account password changes (`C→S 0x0a` → `S→C 0x0b`) and character renames (`C→S 0x3d` → `0x15` + `0x3e`) are
  implemented with atomic save renaming and remembered-login invalidation (automated coverage; live check pending).
  The login screen's New Account button launches a browser URL and sends no login packet.
  See [01](../docs/protocol/01-login.md).

- Leagues with progress (`0x19` → `0x1a`), single-character migration (`0x3f`), and `0x1c` private paging are built;
  bulk Migrate All (`0x40`) returns disabled (`569`) without moving characters ([01](../docs/protocol/01-login.md) §7).
- One connection per character: a newer login ends the older connection and loads the character after it saved; an
  area change is not a second login (not checked with two clients in the real game).
- Selected league modes have server rules with automated coverage and native entry, exit and migration checks.
  Ordinary Hardcore death migrates to the matching softcore base while preserving SSF; Hardcore Ruthless moves to its
  parent, or to Void with the Ruthless setting `hardcoreDeathToVoid` (both live 2026-11-14).
  Carried progress and the death record commit together, source stash/gold stay behind, and stale writes cannot undo it.
  Automated coverage includes lethal ignite, stale death callbacks and one-time death effects
  in ordinary and Ruthless modes.
  Auth, Gateway and dev-server entry reject dead characters and stale tickets; transient failed deaths retry before entry.
  The native character list returned a dead Hardcore Ruthless character in Void with its terminal marker;
  an ordinary Hardcore SSF death returned in SSF Standard and could enter again.
  Full retail mode parity still depends on the server's incomplete gameplay systems.
  SSF isolation and Ruthless rules are described in [league modes](../docs/game/league-modes.md).
- Local startup explicitly resets the cached login gateway to loopback before launching the client, preventing a stale
  remote endpoint from causing DSA handshake failure (General Rhoa Failure #3).
  See protocol/01-login.md.
- **Saves in SQLite (tested, not yet checked with the real client).** Accounts are rows in `data/auth.db`; characters,
  character saves and stashes in `data/characters.db` (WAL, synchronous=FULL), both built from `sql/`
  ([databases](../docs/dev/databases.md); the first server start splits an old `data/saves.db`). A save is rows and
  columns: `character_saves` and its tables, `stash_saves` with its tab headers, and `items`/`item_mods` for every item
  (`SaveRows`); the first Gateway start moves the JSON saves over after a copy, reading each one back before it commits.
  The move was checked on a copy of a real save (a character and a 211-tab stash), not yet played on.
  Solo saves flush at area exit, disconnect, periodic checkpoints and graceful Gateway stops through `live.ps1`.
  Trades and Hardcore deaths also commit earlier personal stash changes.
  Stash moves, purchases, sales, currency used on items, gold respec, the map device and character deletion save all
  their parts in one transaction or none; a failed save rolls back, reloads what it changed and closes the connection.
  Experience and flask charges are saved at the periodic checkpoint (45 s) and at disconnect, experience also at a
  level-up.
  Offered sale items keep their inventory cells, as 3.29's greyed imprints.
  The level comes from the saved experience.
  Unknown save fields are kept; a save holding items the game data doesn't know stops the login.
  JSON saves and accounts.json are imported once (`Saves.cs`, `ItemMoves.cs`, `GameServer.Storage/SaveDatabase.cs`,
  `SqliteAccountStore.cs`; [saves](../docs/saves.md)).

## Not working yet

Nothing yet.
