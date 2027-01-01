# Status: Setup, tooling and tests

Part of [Status](../Status.md); what to build next in this area is in
[roadmap/setup-and-tooling.md](../roadmap/setup-and-tooling.md).

## Works (verified with the real client)

- The 3.29.3c client: login, characters, town, inventory and stash, cosmetics, kills, items, flasks and skills,
  waypoints and transitions, NPCs and shops, the hideout, chat and relog (live run, 2026-11-08). Both 3.29.3c builds
  work with the same code: the release (build 327984) and the 3.29.3.5 hotfix (build 328126; login, zones, combat,
  items and waypoints live 2026-11-09). 3.29.3d (build 328228) runs with the same code too: login, a new character,
  The Twilight Strand and a resync on a headless client, then the same character on 3.29.3.5 (2026-11-11).
  The live scripts (`scripts/re/frida`, the walk-map recorder) hold the release's data addresses and where each
  sits in the hotfix and in 3.29.3d: the component checker names all 537 component parts of 50 objects on both
  (2026-11-11; with the release's addresses alone it named 49 on the hotfix).
  Only the builds listed in `ClientBuilds.cs` run, each recognized by its
  executable's hash; any other is refused (the launcher's `check`, Auth's `keygen` and `patch` and the constants
  extraction on real 3.29.3.5, 3.29.3d and 3.29.3b executables, 2026-11-11).
  Port tools: `scripts/re/port`, `PortMap.java`; the hash-pinned network manifest reproduces selected branches and
  field/data references across 3.29.3b/c/hotfix/d, with whole-program comparator exceptions explicitly unresolved.
  Docs: [tooling](../docs/re/tooling.md) §11 and its network contract evidence.
- Game data extracted from the GGPK in one step: `scripts/dev/extract-data.ps1` regenerates each data file that is
  missing or whose manifest version changed (stamps in `data/extract-stamps.json`); `live.ps1` runs its `-Servers`
  entries (`game-files.zip`, the GGPK root hash) on every start (`-NoExtract` to skip), the full manifest is the
  maintainer's input to `client-sql.ps1 diff`, and the Gateway warns once at startup about any missing file.
  Each game pack build uses its own temporary archive, so an interrupted build cannot block the next one.
  Code: `scripts/dev/extract-data.ps1`, `GameDataFiles.cs`.
  Docs: [GettingStarted](../GettingStarted.md) step 7.
- The servers run without `Client/`: level generation and the Phrecia graph check read `data/game-files.zip` (every file
  of the types they read), the HNC mask and GGPK root hash
  come from `data/client-constants.json`, and Node is not needed
  at run time. `live.ps1` refreshes the root hash before each client start,
  because the gateway list in the GGPK changes it.
  Code: `scripts/re/game-pack`, `GamePack.cs`, `ClientConstants.cs`.
- Player releases, started by hand: a workflow builds a draft
  with a self-contained zip, and `LocalExile.exe` takes a player
  from the client to the game with no SDK, Python or Node installed (`--json` for a GUI).
  Built and its extraction checked on a PC's client;
  the first full client run is the maintainer's check of the first draft.
  Code: `src/LocalExile`, `scripts/release`, `.github/workflows/release.yml`.
  Docs: [releases](../docs/dev/releases.md).
- Steam's 3.29.3c (the release and 3.29.3.5, loose `Bundles2\`) as the client: data extraction, `live.ps1` and the
  player launcher take either layout, and the client runs in standalone mode without Steam (`LooseFilesPatch` in
  `Game.patched.exe`); login, character select and entering the game live 2026-11-11 (3.29.3.5) and 2026-11-12 (the
  release, through the launcher). The 942 tables of both decode identical to the standalone 3.29.3.5 client's.
  Code: `ClientFiles.cs`, `LooseFilesPatch.cs`. Docs: [GettingStarted](../GettingStarted.md) "What you need", step 5.
- Local patching server: the client never contacts the official patch servers. A GGPK whose root hash is zero (the
  client then always patches and times out at "Checking resources") gets one on each start (`root-hash --repair`).
  Code: `GameServer.Patch`, `GgpkMaintenance.RepairRootHash`.
  Docs: [01](../docs/protocol/01-login.md) §1, [GettingStarted](../GettingStarted.md) step 6.
- Dev account service: register, log in, create characters, list every account (JSON-lines over TCP).
  Waypoint's Accounts tab uses it to register accounts and create characters. Code: `GameServer.Host`.
  Docs: [dev-server.md](../docs/dev-server.md).
- Hooks for outside tools such as the desktop launcher: `live.ps1 -Stop` (also with `-Only` or `-NoClient`),
  `live.ps1 -ClientOnly -Walkmaps` (the client and its walk-map recorder against running servers), the
  Gateway's `commands` and `values <kind>` modes (its chat commands, their argument kinds and values, as JSON lines),
  its `crafter` mode with `/item_give` (an item crafter's bases, mod pools and English stat descriptions, and the item
  it composed: [item-crafter.md](../docs/dev/item-crafter.md)), its `labyrinth [yyyy-mm-dd | seed]` mode (a day's four
  Labyrinths: rooms with their map positions, connections and secrets,
  `LabyrinthDay.Listing`), and the dev host's `accounts`.
  Checked on a real setup: `-Stop` ending the servers, every argument kind's values, and
  the account list from the real save database.
  Code: `scripts/dev/live.ps1`, `Modules/Core/Game/Player/Completions.cs`, `ChatCommands.cs`, `GameSession.cs`.
  Docs: [GettingStarted](../GettingStarted.md) step 10, [10](../docs/protocol/10-chat-and-commands.md) §4,
  [dev-server.md](../docs/dev-server.md).
- No compiling in game, and hot reload for modules and mods only: every build precompiles the servers, modules and mods
  to machine code (crossgen2 after the compiler, Debug and Release alike, `Directory.Build.targets`), and each module or
  mod version loads into a context that keeps it (precompiled code is used only there) with every method compiled
  before its `Load`. The servers restart instead of hot reloading (`live.ps1` no longer runs `dotnet watch`).
  Bench (200 monsters): run-time compiles on an area entry 10,966 to 1,851 and on a first Righteous Fire 1,500 to 307;
  what is left is the framework's generic code used with framework types only. A reloaded version stays in memory until
  a restart.
  Code: `Directory.Build.targets`, `ModLoadContext.cs`, `scripts/dev/live.ps1`.
  Docs: [live testing](../docs/dev/live-testing.md) ("hot reload").
- Client control distinguishes explicit password login from a remembered native form submission.
  Password replacement clears the outgoing saved-credential flag and retains the Remember Password preference.
  A remembered-form regression reaches character selection through normal Auth; saved-login preservation is mocked.
  On 3.29.3d the bridge accepts LECE 1.6.0's inline hooks on the socket writer and the instance send;
  3.29.3c (release and 3.29.3.5 hotfix) does not.
  Code: `scripts/dev/client-control.js`, `scripts/dev/test-client-login-writer.cjs`,
  `scripts/dev/test-client-control-specs.cjs`.
  Docs: [client control](../docs/dev/client-control.md).

## Partly working

- One owner for an area's state, its frame (`AreaFrames`, `GameArea`): sessions only read and queue messages, and the
  frame's input phase handles them; every continuation of game code runs in the frame (its SynchronizationContext), so
  the monsters (`GameArea.Monsters`, no longer reached through a player) have no lock, only a Debug owner check. The
  frame's records about its entities are made once (`AreaDelta`) and written to every client with the frame's end: one
  id per entity on every client, the players' own actions included. Life, stats and buffs are components of the area
  (`AreaLife`, `AreaStats`, `AreaBuffs`): systems set them,
  the frame writes what changed since the frame before. The area
  is generated once (`GameEvents.AreaGenerated`) and each player enters it (`GameEvents.PlayerEntered`): its shared
  objects are written once and given to a later client as they are (`AreaObjectRecords`), a player's quest view (NPCs,
  quest objects and blockers, portals) is theirs alone (`Program.ViewOf`). Each skill keeps a stat graph over the
  player's stats (`SkillGraph`). Hit targeting, the monster AI pass, damage auras and ground-item pickups query the area
  grid (`GameArea.MonstersNear`, `InstanceGround.Within`). Not yet checked with the real client; services that reach
  into an area from another one's frame (party, trade) still do.

- Databases from SQL in git ([#734](https://github.com/LocalExile/LocalExile/issues/734),
  [databases](../docs/dev/databases.md)): `auth.db`, `characters.db`, `client.db` (the client's 941 tables, 97 MB of
  SQL, and the 14 generated files the servers read as 45 snake_case tables) and `world.db` (game content, its item and
  jewel catalogues as typed tables) are built and updated from
  `sql/` by each server at startup, one transaction per
  file, a changed merged file refused. `Config/localexile.conf` (written with the defaults
  on the first start) holds the addresses, ports and client folder. CI builds every
  database from scratch and checks the SQL; the merge names pending updates. Verified: the Gateway starting on fresh
  databases with the former seed's counts, every client table and generated file rebuilt identically, a real `saves.db`
  migrated and played on. Not yet: the generated tables
  read from `client.db` in a real-client session.
  Every reader takes the client tables by name as typed rows (`ClientTable`), the servers, the tools and the Python
  scripts (`scripts/dev/clientdb.py`) alike; no `data/tables/` path is read. The Gateway holds every client table in
  memory and builds every catalog in a fixed, logged order before it listens (`WorldLoader`, each module's
  `LoadData`), so no game action reads SQLite or loads data on first use
  ([performance](../docs/dev/performance.md), "Game data in memory"). Not yet checked in a real-client session.
  Code: `GameServer.Storage/SqlUpdater.cs`, `GameServer.Core/Tables/ClientTables.cs`,
  `GameServer.Core/Tables/ClientTable.cs`,
  `GameServer.Gateway/World/WorldLoader.cs`, `GameServer.Core/Config/ServerConfig.cs`.
- Linux: `live.ps1` and `extract-data.ps1` run under PowerShell 7 and the client under Proton
  ([GettingStarted](../GettingStarted.md#linux)). Verified: the extraction, the three test suites, the servers with hot
  reload, and the real client logging in and playing on the Coast. `build-release.ps1` under pwsh builds a linux-x64
  package; its launcher sets up and runs the servers natively.
  The release workflow builds it beside the Windows one. Not yet:
  named clients and the client from a Linux release. Linux `-Walkmaps` captures the real 3.29.3c client;
  the Strand matches in tile hash, both grids, cell heights, doodads and transitions.
  Code: `scripts/dev/platform-linux.ps1`, `scripts/walkmaps/proton.py`.
- Mods: the Gateway loads each `Mods/Binaries/<id>/` (a `mod.json` and an assembly, after the mods it depends on) into a
  load context of its own per version and reloads it,
  with its dependents, when its folder changes; `/mod`, `/mod_reload`,
  `/mod_enable` and `/mod_disable` in chat (the last two last
  across restarts, in `mod-state.txt`; a running Gateway also
  applies that file when a launcher rewrites it).
  A mod with `"leagues": "listed"` loads and runs only where a
  league lists it (`league.json` `mods`), between the modules and the
  other mods; a mod's `Leagues/` and `sql/` (world data) join the
  repository's at start; modules and mods declare `conflicts` and
  `only` (`LeagueModTests`). Live: a module rebuilt as a listed mod, its source unchanged, with a league of its own; a
  character made and played in that league got the mod's content in a map, a Standard character did not.
  Loose `.cs` files in a mod's folder compile with Roslyn when it loads,
  so saving one reloads it; errors go to `/mod`, the log and chat.
  Live: a script saved into a running Gateway's `Mods/Binaries/` loaded, and a broken edit reported its line.
  New areas: `mod.json` `"areas"` copies a game area under its own id, name and HASH16 into the level generator's
  WorldAreas and client.db, and a mod's `files/` is read before `data/game-files.zip` (`DatAppend`, `ModAreaRows`); the
  client gets the same row from the mod's LECE datpatch ([modding](../docs/dev/modding.md), "New areas"). Travel there
  requires a matching `areaRowsDigest` in the LECE 1.7.0 handshake (`LeceHandshake`).
  Gateway verifies LECE table overlays in memory and checks gameplay or full digests before area output.
  Settings: a mod's or module's `settings.json` declares what
  can be tuned (ten types, defaults, limits); the user's values
  are in `data/mods/` and `data/modules/`, checked,
  and a change reloads it ([modding](../docs/dev/modding.md), "Settings").
  A user's modules per league are added and removed in `data/league-modules.json`, over the leagues' own lists.
  Leagues ([modules](../docs/dev/modules.md)) are folders in `Leagues/`,
  read once at start: cards and check boxes as in the real create screen, a parent to migrate to, Void, and
  modules listed per league in its `modules.json`. Characters of a deleted or ended league cannot be entered.
  Not tried in the client: a blocked character.
  Harvest, Heist and Delve are real modules with their own assemblies, which hot-reload, through `IPlayerWorld`.
  Trades and parties, Atlas passives, the crafting bench, cosmetics, vendors, portals and the map device, tattoos,
  the campaign's quests (QuestObjects), hideout editing, chat commands and unique belts are Core modules too.
  The game\'s rules are the `Game` module; the Gateway keeps the framework, game data, saves and connection state.
  What an NPC's options do is the `npcdialogue` module.
  A module runs only for the players whose league lists it, so a hideout
  without Harvest places no station. Not tried in the client after the move.
  The example mods moved to [LocalExile-Mods](https://github.com/LocalExile/LocalExile-Mods) (2026-11-07), where
  `example`, `hello`, `bossloot` and `doubleexperience` were
  later removed; Waypoint installs mods. A release ships none.
  A mod reaches what a module reaches (the Gateway and Game are public; `depends` may name a module). `GameEvents` is
  the shared hook system for modules and mods. `ItemStackLimit` lets a mod change an item type's per-cell stack limit in
  the player inventory and normal grid stash tabs without changing the catalogue's stack size for loot and rewards.
  Stackable types with a Stack component only; both directions of stack limit are allowed (stacks above a lowered limit
  stay until split or moved), while full-stack conversions, card sets, special stash tabs/lockers and generated
  reward piles stay on catalogue sizes. Subscribers run before inventory/stash locks are taken, so they may read
  another store without deadlocking.
  `InstancePacks` lets them change an instance's packs before the draw.
  Mods can read reflected ailments while active and use `PlayerDeath.Cause` for deaths such as an expired Offering.
  `DropRoll.AddTransform` can use the kill or preview's random stream in registration order with existing transforms.
  Changes to `DerivedStats`, pool, source and skill subscriptions refresh the affected player stats on the next frame.
  A mod runs in every league unless it requires listing. On unload the host releases its subscriptions and switches
  (`ChatRoutes.Use`, `ExchangeRateStore.Use`). `GameServer.Modding` is only
  the loader contract and host services (`IMod`, `IModule`, `League`, the context) and depends on nothing of the server;
  `IPlayer`, `IPlayerWorld` (`Program.WorldOf`) and build imports (`CharacterBuildApi.For(mod)`)
  are the Gateway's. A subscriber that throws is logged and skipped.
  Combat events for mods: `MonsterHitDealt` and `MonsterDamageOverTime` carry a `DamageSource` (kind and skill),
  `PlayerHitAvoided` reports evaded, dodged, suppressed and blocked hits, and `PlayerRecovered` reports life, mana and
  energy shield recovery by source, raised once the work's pool writes are done (a handler's change is kept; on-kill
  reports may still run under the kill's combat lock); with no subscriber their scopes record nothing and cost nothing.
  Played in the live client (3.29.3c) on `fb17dfb27d`: instant and minion leech with a `PlayerRecovered` listener,
  a listener killing a player (normally and on an area exit), and despawning a `CannotDie` monster; nothing was off.
  League reward chests (Incursion, Heist, Betrayal, Expedition) run `ChestDrops` as other containers do.
  The dev chat commands are the `gm-commands` mod in LocalExile-Mods; `/reload` and `/lastpackets` are the Gateway's.
  Not tried in the client yet.
  `live.ps1` builds the projects in `Mods\Source\` into `Mods\Binaries\`.
  Live: the running Gateway loaded the example mod by itself when it was first built.
  Unit-tested (`ModHostTests`): every hook, two mods' modifiers together, a reload starting the state over, a
  dependency arriving later and reloading its dependent, a failed load leaving no hook, and the watcher.
  Live (2026-11-12, #822): a rebuild of the Game module with a player in The Twilight Strand reloaded the 24 modules
  seven times in a row: at rest, in a fight, and after a death and a new entry into the same
  instance; movement went on and a buried monster rose for the new rules afterwards.
  An occupied area picks up reloaded Game rules on its next frame, and an empty instance picks them up on re-entry.
  Assemblies load from a private temporary disk copy; original build outputs remain free, and a later start removes
  the copies.
  Unit-tested: the copies' cleanup (`ModCopyTests`), user settings over the declared defaults (`ModSettingsTests`), a
  user's module changes over the leagues' lists,
  and a module lifetime's stop releasing what it owns (`ModuleLifetimeTests`).
  Missing: mods replacing catalog rows, and the hooks not yet tried with the client (drops, experience, stats, packets).
  Code: `src/GameServer.Modding/`, `ModHost.cs`, `ModLoadContext.cs`,
  `ModScripts.cs`, `ServerLeagues.cs`, `Program.Mods.cs`,
  `Modules/Core/Game/Player/ModuleWorld.cs`, `Modules/`, `src/GameServer.Modding/Mod.props`.
  Docs: [modding](../docs/dev/modding.md).

- `/god` (gm-commands) sets `Player.Immune`: no damage and no life or energy shield lost to enemies or the area, and
  no execute (Oba's trove, drowning, a linked target's death, a monster's Culling Strike); the character's skill costs
  (life costs, Bladefall) still apply. Robot-checked against a lethal `/hit` (2026-12-09).

- Read-only passive graph tooling exports pinned 3.29.3c topology and a merged PSG as `data/` analysis artifacts.
  Parsing and merging have automated round-trip, malformed-input and ordinary-tree preservation coverage.
  The exporter refuses modified source graphs and never installs its output into the client archive.
  This is data tooling only; Gateway consumers and native integration remain later work.
  This standalone layer has no new native launch proof; client archive mutation requires separate agreement.
  Code: `PassiveSkillGraph.cs`, `AdditionalAscendancyGraph.cs`, `GameFileSystem.cs`, `scripts/re/passive-graphs`.
  Docs: [passive graph data guide](../docs/dev/passive-graph-data.md).

- Several stacks and clients on one PC: `live.ps1 -PortBase N` runs a checkout's servers on their own five ports
  (remembered in `data\stack.json`; Auth now sends the client to that Gateway), `-Session NAME` starts more clients of a
  stack, each in its own folder with its own settings file, saved login, `Client.txt` and PID record, and `-Stop` stops
  the checkout's own servers and clients. Whatever `live.ps1` stops is the checkout's own; a stack off the default ports
  never writes the shared GGPK gateway list. The bridge (`--session`) attaches to its session's client and filters the
  Gateway's chat replies by that client's connection.
  Verified: a stack on 21000-21004 started,
  restarted and stopped next to another checkout's live stack and client on the
  default ports, which kept running; a session client started in its own folder on that stack (its own `Client.txt`,
  the linked GGPK, the shared sound banks and Streamline through junctions).
  Tests: `scripts/dev/test_live_client_only.ps1`
  (ports, sessions, PID records, process ownership, the real gateway-list read while the GGPK is held),
  `test_client_control.py` (a real process started through a real junction), `GgpkMaintenanceTests`. Not yet seen live:
  the session's settings file in use and a bridge login on a
  session (the memory guard stopped the client while loading).
  Code: `scripts/dev/live.ps1`, `scripts/dev/client_control.py`, `GatewayEndpoint.cs`.
  Docs: [live testing](../docs/dev/live-testing.md#several-stacks-and-clients).

- Campaign automation: `scripts/dev/campaign.ps1` starts the checkout's servers if needed (`-PortBase`), opens its
  own session client (`-Session`, default `campaign`; `-Nullifier`), logs in, creates a fresh character (or continues
  one) and plays the quest order through the control bridge with `/god immune`, teleports and `/kill`; quest progress
  comes from the quest engine reacting to the real kills, pickups, object use and NPC talk. Resumable (done quests and
  steps are skipped), with diagnostics and recoveries for stuck steps; servers on its ports that are not the
  checkout's, a missing `Game_CHARACTERS_DB` (unless `-AllowDefaultSaves`),
  a Gateway on another save database and a second
  run on the same session stop the run. Step files: Acts 1-10 and the
  Epilogue (`scripts/dev/campaign/quests/`); a quest without one is
  reported "not implemented". Dev commands `/state`, `/kill`, `/quest_preset`, `/god immune`; `/tp` also finds the ids
  `/state` reports and the objects quest rules watch.
  The same driver played Acts 1-10 and the Epilogue live before the game moved into modules; on the quest engine's Act 1
  it is checked offline only (runner tests against a simulated server, `test_client_control.py`).
  Code: `scripts/dev/campaign/`, the `gm-commands` mod (LocalExile-Mods).
  Docs: [campaign automation](../docs/dev/campaign-automation.md), [10](../docs/protocol/10-chat-and-commands.md).

- Debugging aids: timestamped server logs, whole exceptions with stack traces (a failing packet handler names its
  messages), the reason on every `DISCONNECT` line, archived logs of the last 10 full runs, each connection's last 256
  packets (printed after an error or an unexplained disconnect, dumped to `logs\packets`, `/lastpackets`), `Game_TRACE`
  categories, `scripts/dev/bugreport.ps1` and `scripts/re/frida/trace-crash.js`.
  Routine outgoing packet summaries use a bounded background queue; explicit packet tracing stays synchronous.
  Unit-tested (`ServerLogTests`), the archive pruning and the bug report (logs held open, names
  in every form) checked with scripts; a live run that catches a client crash with the dumps and `trace-crash.js` is
  still to do, and so is checking that `trace-crash.js` reads the client's receive pump right.
  Code: `ServerLog.cs`, `PacketHistory.cs`, `Program.Connection.cs`, `scripts/dev/live.ps1`.
  Docs: [debugging](../docs/dev/debugging.md).

- In-game bug reporting (`/bug`, `Game.BugReports`): captures redacted local drafts with 4-character short codes,
  co-op ownership checks, per-player cooldowns, and off-frame relay submission; mods call `Game.BugReports.CaptureAsync`
  and `SubmitAsync`. Unit-tested locally; live client confirmation flow not yet verified.
  Code: `src/GameServer.Gateway/BugReport/`, `Modules/Core/Game/BugReports.cs`.
  Docs: [bug reporting](../docs/dev/bug-reporting.md).

- Cheap session clients: `live.ps1 -Session S` starts every session client through `scripts/dev/nullifier.py`, which
  spawns it in its session folder inside a kill-on-close job, with a Frida agent that gives its two-copies mutexes
  session-local names (so it never takes one of the two Global\PoERunMutexA/B slots the user's client needs), keeps
  its window from taking focus, never lets it confine, move, capture or hide the user's mouse, install global input
  hooks or register background raw input, and sets below-normal priority and EcoQoS; `-Nullifier` adds the engine's
  own Null renderer (no GPU device; the agent fixes the Null index buffer's missing format, which crashed area entry),
  working-set trimming, the allocator returning freed memory at once (mimalloc `purge_delay=0`) and the Null buffers'
  unused CPU copies left uncommitted until touched. `live.ps1 -Agent` starts the servers and one such client (port
  block picked automatically when none is recorded). New sessions default to the cheap DirectX 11 preset. Live
  2026-10-31: login, play, slash commands, chat, `/tp`, waypoint travel and `/goto` with both renderers; DirectX 11
  preset 4.3 GB commit, 1.7 GB VRAM; Null (lean defaults) 1.58 GB commit (1.93 GB before), no GPU memory, ~20 % of a
  core in town, 5–9 % standing after travel (a normal client: 7.5 GB, 3.4 GB VRAM, 37 %). The coverage tour
  (`nullifier-tour.py`: every act's town and a combat area, the Act 1 boss area, a map, the hideout, a fight with the
  default attack in each combat area) passed 27/27 under Null with the lean defaults; startup movies are skipped
  (`--nologo`) and the loading-screen movies close by themselves. The game database cannot be shared between clients:
  loaded tables hold process-specific pointers (headless client §6).
  Offline tests: `test_nullifier.py`, `test-nullifier-mutex.cjs`, `test_client_control.py`, `test_live_client_only.ps1`.
  Code: `scripts/dev/nullifier.js`, `nullifier.py`, `nullifier-measure.ps1`, `nullifier-bench.py`, `nullifier-tour.py`.
  Docs: [headless client](../docs/dev/headless-client.md).

## Not working yet

Nothing yet.

## Tests

The three suites are `tests/GameServer.Core.Tests`, `tests/GameServer.Data.Tests` and `tests/GameServer.Gateway.Tests`.
Gateway tests cover core Gateway invariants (saves, hot reload, module/mod hosts, client builds, lockstep); `tests/` is
maintainer-only (`AGENTS.md`, contributors run local tests without committing them).

## Tooling

PerfBench measures [juiced T16 Lockstep frames](../docs/dev/performance.md#juiced-t16-lockstep) in process.
PR hygiene checks the template, status entries and maintainer-only `tests/` policy, and flags possible unused methods.
The Gateway suite checks save round-trips and framework invariants. Separate checks cover docs, SQL and protected files.
See the [PR checks](../docs/dev/pr-checks.md) and [review checklist](../docs/dev/review-checklist.md).

Everything used to work out the protocol is in the repository: the Ghidra, Frida and Python scripts in `scripts/re/`,
our own tools in `Tools/`, and how to install the third-party ones in [GettingStarted](../GettingStarted.md)
("Third-party tools").
The full reverse-engineering setup has not yet been rebuilt from a fresh clone;
if something is missing, fix the guide.

Every network message of the client is listed, in both directions, generated from the binary.
S→C: [schema.md](../docs/protocol/schema.md), the four factories (instance 272, world 63, login 27, patch 6 classes),
each equal to its factory switch's explicit cases.
C→S: [c2s.md](../docs/protocol/c2s.md), instance 354, login 28 and patch 4 ids, from every caller of the stream flush.
The [offline length audit](../docs/re/tooling.md) checks the Gateway's fixed lengths and emits instance candidates.
Code: `scripts/re/ghidra/ReadSchema.java`, `SendSites.java`, `scripts/re/schema_md.py`, `c2s_md.py`.

Optional [native client control](../docs/dev/client-control.md) provides CLI/JSON RPC for development without repeated
UI input.
It targets the copied standalone 3.29.3c client and local services only.
Login keeps waiting within its existing timeout when success 0 precedes authenticated state 3.
Mocked execute/RPC regressions cover this wait, rejection 6 and timeouts; this fix has no new native verification.
It also creates and deletes characters, travels by waypoint (by WorldAreas Id too), waits for an area and knows the
current area; it uses items, deposits into the stash and picks up ground items (the campaign driver's requests).

## Doc caveats

`docs/re/003`–`004` are early notes with known errors (for example "login is HTTPS"; it is custom TCP, see `re/007`).
Treat them as history, not reference.
