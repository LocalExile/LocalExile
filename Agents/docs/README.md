# Documentation index

Protocol reference and reverse-engineering notes for the Path of Exile 3.29.3c client. Their code addresses and
message ids hold for every allowed client build (`ClientBuilds.cs`); their data addresses are 3.29.3c's
(the tooling manual now lives in the reverse-engineering project). What works now is in
[../Status.md](../Status.md), what to build next in [../Roadmap.md](../Roadmap.md). Start with
**[protocol/00-overview.md](protocol/00-overview.md)**.
([re/tooling.md](re/tooling.md) §11). What works now is in
[../Status.md](../Status.md), what to build next in [../Roadmap.md](../Roadmap.md).

## Protocol (consolidated, current)
| Doc | Content |
|---|---|
| [protocol/00-overview.md](protocol/00-overview.md) | processes, ports, the full message sequence from launch to the HUD, conventions |
| [protocol/01-login.md](protocol/01-login.md) | login connection: key blobs, handshake, framing and encodings, messages, our login server |
| [protocol/02-instance-connection.md](protocol/02-instance-connection.md) | instance client, connect path, opening, 0x11 encryption, pump, handler groups, dispatcher, tick |
| [protocol/03-area-and-world.md](protocol/03-area-and-world.md) | 0x1d, 0x7d, 0x22, world queueing and activation, 0x21, spatial index |
| [protocol/04-player-entity.md](protocol/04-player-entity.md) | object type register (MurmurHash2), 0x2bb, the component blob and every component |
| [protocol/05-inventories-and-ui.md](protocol/05-inventories-and-ui.md) | inventory manager, 0xc0, Inventories.dat, 0x3d Atlas tree presets |
| [protocol/07-latency-visibility-movement.md](protocol/07-latency-visibility-movement.md) | tick/ack and HNC, wake zone (visibility), movement |
| [protocol/08-area-transitions.md](protocol/08-area-transitions.md) | area transitions: the object and blob, tile objects (model, rotation, height), the atlas, every area's transitions in the Gateway |
| [protocol/09-area-change.md](protocol/09-area-change.md) | changing area through an exit, instance details (0x27), the instance chooser |
| [protocol/10-chat-and-commands.md](protocol/10-chat-and-commands.md) | chat input (0x15), server replies, stats update (0x1b3), dev commands |
| [protocol/11-skills.md](protocol/11-skills.md) | skills: ActiveSkillManager, basic actions from the .ot, the Actor skill list, the default attack, stat keys, gem casts, buffs (0x1c1/0x1c2), Righteous Fire |
| [protocol/13-items.md](protocol/13-items.md) | items: types and the item data, inventories with items (0xc0, 0xbf), moving, sockets, the ground, equipment on the model, requirements, gem skills |
| [protocol/14-monster-packs.md](protocol/14-monster-packs.md) | monsters in areas: MonsterPacks, rarity, room points (the camp's "mapboss"), the doodad hook and room fitting |
| [protocol/15-progression.md](protocol/15-progression.md) | experience and levels from kills, the Passive Skill Tree (0x33, 0x34), loot |
| [protocol/16-waypoints.md](protocol/16-waypoints.md) | waypoints: the object, activated waypoints (0x4c), the World panel (0x7b), travel (0x4d), quest flags in the Player component, what reveals pins |
| [protocol/24-vendor-recipes.md](protocol/24-vendor-recipes.md) | vendor sale quotes, common recipes, priorities, atomic payment and remaining parity gaps |
| [protocol/25-gem-supports.md](protocol/25-gem-supports.md) | linked supports, native badges, shared combat calculations and execution gaps |
| [protocol/26-rage.md](protocol/26-rage.md) | generic Rage: the 3.25 rules, gain, loss and its stats |
| [Vaal souls](protocol/27-vaal-souls.md) | Actor budgets, collection policy and pending native acceptance |
| [protocol/28-player-trade.md](protocol/28-player-trade.md) | trade between players: requests (0xba, 0xb0), known players (0xa7), the window's 0xb8 flags and acceptance, party/friend requests read |
| [protocol/29-currency-exchange.md](protocol/29-currency-exchange.md) | Faustus's Currency Exchange: the window (0x7b kind 0x5e), its orders and markets, the official rates |
| [protocol/30-settlers-kingsmarch.md](protocol/30-settlers-kingsmarch.md) | Settlers / Kingsmarch: ruleset 0x9b (0x1f/0x1e/0x2c9/0x2ca), 0x7b screens, Recombinator (0x28f/0x291/0x293/0x10b), native hub and Waypoint settings |
| [protocol/31-presentation-audio-and-polish.md](protocol/31-presentation-audio-and-polish.md) | 3.29.3c/d presentation, audio, VFX, and UI-refresh wire layouts (0x263, 0x225, 0x174, 0x166, 0x175, 0x15c, 0x1c8, 0x26f–0x271, 0x19d–0x19f, 0x2af, 0x2d8, 0xcb), stash audio and Talk ordering contracts, and the 6 client-unprovable server-trigger tables |
| [protocol/17-npcs.md](protocol/17-npcs.md) | NPCs: the object, town placements, talking (0x24 → 0x84), dialogue closed (0x85) |
| [protocol/21-hideouts.md](protocol/21-hideouts.md) | hideouts: unlock flags and league quest flags, the Hideouts keys, `.hideout` decorations, /hideout (0x16 command 45) and the Hideout button (0x17a), HideoutDoodad data, the map device and its window (0x7b kind 5) |
| [protocol/18-stash.md](protocol/18-stash.md) | the stash: the object, tab lists (0x21, 0x136), opening (0x7b kind 1), tab contents (0xc7 → 0xc0 + 0xc8), the account's stash |
| [protocol/19-gems.md](protocol/19-gems.md) | gems: the SkillGem item data, levels from experience, the game data for levels, variants, Vaal gems, requirements, quality and supports |
| [protocol/20-damage.md](protocol/20-damage.md) | damage packets: types and conversion order, gain as extra, per-type mitigation, damage over time and ailments |
| [protocol/22-pause.md](protocol/22-pause.md) | pause from the Escape menu: C→S 0x1d4, S→C 0x1d3 (world +0xb9c/+0xb9d), what the Gateway freezes |
| [protocol/23-microtransactions.md](protocol/23-microtransactions.md) | microtransactions: the owned lists and their loaded flags (C→S 0x1f2, S→C 0x1f4/0x1f5), the Cosmetics tab (C→S 0x1f9, the worn table in S→C 0x1f3), cosmetics on the model and in the stats (ItemisedVisualEffect) |
| [protocol/12-quests.md](protocol/12-quests.md) | quests: the data tables, the quest engine and its rules, Act 1 quest by quest |
| [protocol/06-debugging-log.md](protocol/06-debugging-log.md) | every live run, crash and fix, and lessons |
| [protocol/address-index.md](protocol/address-index.md) | all client addresses by subsystem |

## Generated references
| Doc | Content |
|---|---|
| [protocol/schema.md](protocol/schema.md) ([json](protocol/schema.json)) | read sequence of every component deserializer and of every S→C message class (instance, world, login, patch) |
| [protocol/c2s.md](protocol/c2s.md) ([json](protocol/c2s.json)) | every C→S message (instance, login, patch): class, writer, length, senders |
| [re/components.md](re/components.md) ([json](re/components.json)) | every component class the client registers: pool, factory, vtables |
| [re/object-types.md](re/object-types.md) | component list of every object type (`Metadata/...`), from the `.ot` files |

How to regenerate them: [re/tooling.md](re/tooling.md) (the manual itself now lives in the
reverse-engineering project).

## Reverse-engineering findings

The findings live in `re/`. The tools that read the client, the data they produce and the database
compiled from these findings live in the reverse-engineering project **`F:/LocalExile-RE-Database`**
(see [re/tooling.md](re/tooling.md)); the findings stay here, because the protocol reference and the
roadmap cite them.

| Area | Documents |
|---|---|
| Connections and protocol | [007 login is custom TCP](re/007-login-is-custom-tcp.md) · [008 handshake and encryption](re/008-login-handshake.md) · [009 login message set](re/009-login-messages.md) · [010 live login to instance](re/010-live-login-to-instance.md) |
| The binary and the workshop | [003 REA/Ghidra workflow](re/003-rea-native-workflow.md) · [004 redirect and servers](re/004-redirect-and-servers.md) · [tooling](re/tooling.md) |
| Generated client tables | [components](re/components.md) ([json](re/components.json)) · [object types](re/object-types.md) |
| Systems | [011 level generator](re/011-level-generation.md) · [012 projectile execution](re/012-projectile-execution.md) · [013 Atlas](re/013-atlas-progress.md) · [buff descriptors](re/client-buff-descriptor-consumers.md) · [recovery timing](re/recovery-timing.md) |
| Game rules | [ascendancy](re/ascendancy-client-3.29.3b.md) · [fracturing and mirror](re/fracturing-mirror-mechanics.md) · [Hinekora's Lock](re/hinekora-lock.md) |
| Currency orbs vs Craft of Exile | [alchemy](re/alchemy-coe.md) · [alteration](re/alteration-coe.md) · [annulment](re/annulment-coe.md) · [augmentation](re/augmentation-coe.md) · [chance](re/chance-coe.md) · [chaos](re/chaos-coe.md) · [eldritch ember](re/eldritch-ember-coe.md) · [eldritch ichor](re/eldritch-ichor-coe.md) · [enkindling](re/enkindling-coe.md) · [exalted](re/exalted-coe.md) · [instilling](re/instilling-coe.md) · [regal](re/regal-coe.md) · [transmutation](re/transmutation-coe.md) · [vaal](re/vaal-coe.md) |

## How-to

[Client projectile execution](re/012-projectile-execution.md): frozen 3.29.3b research, execution rules,
client/server contracts, six ordinary witnesses, reproducible reference checks and explicit correctness gaps.
This research does not change the production simulator or certify native/official-server parity.
Its citations of `Agents/docs/re/client-*.md` at fixed commits, and 11-skills' `action-hit-packet-3.29.3b.md`
(`research/poe-rea-reference`), point at peer research repositories; those files and commits are not in this one.

[Projectile framework](game/projectile-framework.md): sole production simulator and skill-provider boundary.
[Projectile skills](game/projectile-skills.md): Fireball, Kinetic Blast, catalog policies, evidence and client checks.
| Doc | Content |
|---|---|
| [../GettingStarted.md](../GettingStarted.md) | setup from a fresh clone, third-party tools, troubleshooting |
| [re/tooling.md](re/tooling.md) | where the reverse-engineering toolchain went: Ghidra headless scripts, Python helpers, GGPK dump tool, Frida through REA, recipes, porting to a new client build |
| [re/client-buff-descriptor-consumers.md](re/client-buff-descriptor-consumers.md) | Mod-derived Buff descriptor ownership/transfer evidence; actual consumer and output retained as Known issues |
| [re/011-level-generation.md](re/011-level-generation.md) | the client's level generator: stages, RNG, topology pick, tile hash, generation traces; the server port in progress |
| [re/013-atlas-progress.md](re/013-atlas-progress.md) | Atlas completed maps without Ghidra: schema filter, `/raw`, Capstone walk, 0x1a3 / 0x1a4 |
| [dev/releases.md](dev/releases.md) | making a release, versions and commit subjects, what a package holds, `LocalExile.exe` and its `--json` events |
| [dev/pr-checks.md](dev/pr-checks.md) | reviewing a pull request: the docs scan, the reviewer warnings (`pr_warnings.py`), where the queue stands (`pr_queue.py`), the labels, the files only the maintainer approves, how status and roadmap lists merge |
| [dev/review-checklist.md](dev/review-checklist.md) | concise pre-PR verification pass: PoE 3.29 parity evidence, 6-exit lifecycle and `RuleTable`, 4-scenario co-op matrix, saves/sibling-opcode sweep, dead-code sweep, `mod-compat`, and `fidelity_audit.py` |
| [dev/debugging.md](dev/debugging.md) | log timestamps and archives, error stack traces, the packet history and dumps, `Game_TRACE`, client crashes, `bugreport.ps1` |
| [dev/performance.md](dev/performance.md) | hot paths: the rule and the guard for code that runs per hit or per stat lookup, and how to measure it; measuring a stack's startup, memory, area creation and busy-instance CPU (`scripts/perf/startup.ps1`, `scripts/perf/PerfBench`), results and the remaining costs |
| [refactor/actor-runtime.md](refactor/actor-runtime.md) | the actor-runtime refactor: one area encounter host/contract for scripted bosses, invariants, exceptions, rollback and validation evidence |
| [refactor/monster-ai.md](refactor/monster-ai.md) | the monster AI pipeline refactor: `AreaAiScheduler`, `AreaMonsterAiNext`, intents, `IntentExecutor`, invariants and verification |
| [dev/databases.md](dev/databases.md) | the SQLite databases (`auth`, `characters`, `client`, `world`) built from `sql/`: adding an update, the updater, `client-sql.ps1` and the generated files in `client.db`, the SQL checks and owners |
| [dev/editable-game-data.md](dev/editable-game-data.md) | what game data can become editable in SQLite, the client-compatibility boundary, the snapshot/cache design and the phased plan |
| [dev/combat-effect-rules.md](dev/combat-effect-rules.md) | supported combat rules in `world.db`, the shared Frenzy roll and how to verify a rule edit |
| [dev/effect-rules-design.md](dev/effect-rules-design.md) | where the effect rules are going: what the client shows, sources, events, order, conditions, effects, triggers, the order of work |
| [dev/drop-data-schema.md](dev/drop-data-schema.md) | the drop tables in SQLite: what seeds them (client tables, `sql/updates/world/`), load and edit rules |
| [dev/modules.md](dev/modules.md) | the layers: leagues and their `league.json`, what stays in the Gateway, modules, what a module sees |
| [dev/modding.md](dev/modding.md) | mods in `Mods/Binaries/<id>/`: `mod.json`, writing one (LocalExile-Mods), the hooks, reloading, limits |
| [dev/item-crafter.md](dev/item-crafter.md) | the item crafter hook for tools: the Gateway's `crafter` mode (bases, mod pools, stat descriptions) and `/item_give` |
| [dev/campaign-automation.md](dev/campaign-automation.md) | the campaign driver: `campaign.ps1`, the runner, quest step files and verbs, `/state`, `/kill`, `/quest_preset`, its own ports and client session |
| [dev/headless-client.md](dev/headless-client.md) | cheap clients for agent sessions: the engine's Null renderer, per-client settings, frame cap, process limits, `nullifier.py`, measurements |
| [dev/live-testing.md](dev/live-testing.md) | running the client against our servers: rules, several stacks and clients (`-Session`, `-PortBase`), hot reload, a good run, troubleshooting, env vars |
| [dev/character-stat-lifecycle.md](dev/character-stat-lifecycle.md) | character stat publication across area transfers: ownership, the recovery contract, the snapshot cache, native evidence |
| [dev/passive-graph-data.md](dev/passive-graph-data.md) | pinned PSG format and read-only analysis exports; no client installation or gameplay integration |
| [dev-server.md](dev-server.md) | the JSON-lines dev server, `GameServer.Auth` and `GameServer.Patch` usage |
| [saves.md](saves.md) | how player progress is saved: the SQLite save database, transactions, what a failed save does |
| [game/fortification.md](game/fortification.md) | melee-hit protection and the explicit server model |
| [game/power-of-purpose.md](game/power-of-purpose.md) | Power of Purpose mana conversion: the calculation model, rounding, consumers |
| [game/steel-willed-armour.md](game/steel-willed-armour.md) | Steel Willed: the chance to double armour against one hit |
| [game/arcane-might.md](game/arcane-might.md) | spell increased/reduced transfer to attacks, source inventory and implementation boundaries |
| [game/maps.md](game/maps.md) | 3.29 maps and the Atlas: the 20 generic map bases, tiers, drops, Voidstones (rules to build to) |
| [game/currency-drops.md](game/currency-drops.md) | currency DropLevels, the hardcoded weights, the 3.26-3.29 changes and the drop penalty |
| [game/boss-drops.md](game/boss-drops.md) | boss unique pools, boss-only currency, known drop chances |
| [game/drop-research-roadmap.md](game/drop-research-roadmap.md) | the working checklist for currency, card, boss and penalty research |
| [game/loot-parity-checklist.md](game/loot-parity-checklist.md) | loot systems vs retail: owner code, rule source, status and tests per row |
| [game/king-in-the-mists.md](game/king-in-the-mists.md) | The King in the Mists: Crux entry, both forms, phase data, skills, loot and implementation boundaries |
| [game/sirus.md](game/sirus.md) | Sirus: arena, forms, kit, clips and their events, storms, mods; the client code side in [game/sirus-client.md](game/sirus-client.md) |
| [game/gambler.md](game/gambler.md) | Gambler node checklist, incoming elemental ailments and read-only opt-in |
| [game/aristocrat.md](game/aristocrat.md) | Aristocrat node checklist: gem levels/quality, attribute requirements and conditional immunities |
| [game/ancestral-commander.md](game/ancestral-commander.md) | Ancestral Commander node checklist: every node but Spirit of Rakiata has a consumer (Deathrattle, the strike nodes, the four Spirits and Forest of Ancestors partly); read-only opt-in |
| [game/paladin.md](game/paladin.md) | Paladin node checklist: small nodes, stationary consecrated ground, Paladin Aura, enemy aura and taunt, relics, link skills and opt-in |
| [game/polytheist.md](game/polytheist.md) | Polytheist node checklist: rings, legal builds, consumers, engine gaps and opt-in |
| [game/surfcaster.md](game/surfcaster.md) | Surfcaster node checklist: fishing-rod crits and cast speed, Ghost of the Deep, reversed chill, monster ailments and flee |
| [game/ascendancies.md](game/ascendancies.md) | selection, points, saves and the Phrecia play gate |
| [game/phrecia-ascendancies.md](game/phrecia-ascendancies.md) | what makes a Phrecia class complete, per-class acceptance |
| [game/juggernaut.md](game/juggernaut.md) | Juggernaut node checklist |
| [game/slayer.md](game/slayer.md) | Slayer node checklist |
| [game/hierophant.md](game/hierophant.md) | Hierophant node checklist |
| [game/harbinger.md](game/harbinger.md) | the Phrecia Harbinger opt-in on the Occultist graph |
| [game/labyrinth-trials.md](game/labyrinth-trials.md) | Trials of Ascendancy and the Labyrinth: the objects, room links, traps, the Lord's Labyrinth quest, Izaro's arenas |
| [game/phrecia-modules.md](game/phrecia-modules.md) | optional Phrecia class sources, league composition and reload ownership |
| [game/antiquarian.md](game/antiquarian.md) | all nine node consumers, verified-graph admission, legal builds and native acceptance |
| [game/campaign-quests.md](game/campaign-quests.md) | the quest engine's pieces in the Gateway and the modules, the act files, adding a quest and an act, quest passive and respec points |
| [game/behemoth.md](game/behemoth.md) | optional Behemoth sources, shared Rampage/Vaal engines and current validation limits |
| [game/whisperer.md](game/whisperer.md) | optional Whisperer sources, shared Mana/Recoup/Blind engines and validation limits |
| [game/unique-jewels.md](game/unique-jewels.md) | the 185 unique jewels, their effects and what the passive-socket server supports |
| [game/cluster-jewels.md](game/cluster-jewels.md) | cluster jewels: the game's rules, their mods and what the server does with them |
| [game/radius-jewels.md](game/radius-jewels.md) | all 76 radius unique jewels: radius/ring model, mechanics, reusable timeless pieces and implementation plan; 42 jewels with server-side effects, 33 threshold items with client/server threshold checks, Lioneye's Fall's item source/client conversion, and the generated Impossible Escape keystone bypass |
| [game/radius-jewel-list.md](game/radius-jewel-list.md) | generated radius unique jewel table with radius, limit, mechanism, effect and support status |
| [game/timeless-jewels.md](game/timeless-jewels.md) | Legion timeless jewels: item data, seed/conqueror rules, node replacement algorithm, radius geometry and implementation plan |
| [game/timeless-jewel-list.md](game/timeless-jewel-list.md) | generated full list of timeless keystones, notables, small passives, 96 additions and 16 Militant Faith devotion mods with support status |
| [game/cluster-jewel-list.md](game/cluster-jewel-list.md) | generated full list of cluster notables, small-passive themes and keystones with support status |
| [game/tattoos.md](game/tattoos.md) | all 100 tattoos: mechanics, target/limit rules, the C->S 0x77 / 0x33 fifth-list protocol, acquisition, interactions and the full per-item status table |
| [re/ascendancy-client-3.29.3b.md](re/ascendancy-client-3.29.3b.md) | native identity and point evidence |
| [re/fracturing-mirror-mechanics.md](re/fracturing-mirror-mechanics.md) | Fracturing Orb and Mirror of Kalandra rules |
| `re/*-coe.md` | each currency orb compared with Craft of Exile: [alchemy](re/alchemy-coe.md), [alteration](re/alteration-coe.md), [annulment](re/annulment-coe.md), [augmentation](re/augmentation-coe.md), [awakener](re/awakener-coe.md), [chance](re/chance-coe.md), [chaos](re/chaos-coe.md), [eldritch ember](re/eldritch-ember-coe.md), [eldritch ichor](re/eldritch-ichor-coe.md), [enkindling](re/enkindling-coe.md), [exalted](re/exalted-coe.md), [instilling](re/instilling-coe.md), [regal](re/regal-coe.md), [transmutation](re/transmutation-coe.md), [vaal](re/vaal-coe.md) |
| [re/hinekora-lock.md](re/hinekora-lock.md) | Hinekora's Lock state, C→S 0x29d / S→C 0x2a0 preview and the native commit evidence |
| [game/league-modes.md](game/league-modes.md) | Hardcore deaths, SSF isolation, Ruthless native rules and editable balance |
| [game/survivors-mode.md](game/survivors-mode.md) | the Survivors league (the mod `survivors`): run, rewards, native window/animations, limits |

## Working notes (history)
- [re/007](re/007-login-is-custom-tcp.md)–[010](re/010-live-login-to-instance.md): the notes these documents were
  consolidated from (login TCP, [handshake](re/008-login-handshake.md), [message tables](re/009-login-messages.md),
  live instance notes). `re/009` still has the most complete login message tables.
- [re/003](re/003-rea-native-workflow.md) (the first REA/Ghidra setup) and [re/004](re/004-redirect-and-servers.md)
  (the first redirect and server layout): early notes, superseded by GettingStarted and re/tooling. Verify before use.

[Recovery timing](re/recovery-timing.md): read-only client pool tracing, native prediction inputs and ES verification limits.

[Native client control](dev/client-control.md): CLI and persistent JSON RPC for local launch, login, character selection, commands and state reads through the 3.29.3c client.
