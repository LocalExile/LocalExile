# Status: Hideouts, crafting stations and maps

Part of [Status](../Status.md); what to build next in this area is in
[roadmap/hideouts-and-maps.md](../roadmap/hideouts-and-maps.md).

## Works (verified with the real client)

- Guarded Hoards adds guards around map deposits and awards sulphite on each guard kill.
- Idols (Legacy of Phrecia; the mod `idols` in LocalExile-Mods): they drop in maps, the 41 unique ones too, can be gambled at Faustus, lie in the Atlas screen's side panel and add their modifiers to the maps opened.
  The 3.29.3 clients have no Idol panel, so the Idol inventory is the map device's storage grid: 4 by 5 cells, one loadout.
  Docs: [Idols](../docs/game/idols.md).
- Heist Locker is placed in each hideout and opens its native window (0x7b kind 0x37).
  The native window handler and visible state were verified through the real client.
  Its placement supports the hideout editor; 0x00fc quick-move and 0x002a HeistStorageLayout region guards are wired.
  See [21](../docs/protocol/21-hideouts.md), Heist Locker.
- Horticrafting Station (2026-10-27): placed beside the ordinary bench in every selected hideout; interaction opens
  the native recipe browser (0x7b kind 0x39).
  C→S 0x274 carries the selected HarvestCraftOptions HASH16 (captured live: ReforgeFire 0xa3e5); S→C 0x276 carries the
  crafted item id and clears the panel's pending state, so Craft can be clicked repeatedly without reopening.
  All 74 `HarvestCraftOptions` recipes execute on the item in HarvestCraftingItem, including targeted/affinity reforges,
  augments, modifier conversions, body-armour/weapon quality enchants, essence/set exchanges (with stack and basetype
  cost scaling), divination-card rerolls and gambles, influence rerolls/reforges, corrupted-map rerolls, Ruthless
  support-gem swaps and Facetor's Lens (`StoredExperience`, applicable to skill gems).
  Essence, set (oils, fossils, catalysts, fragments) and divination-card exchanges currently roll uniformly over the
  eligible target pool rather than using retail drop weights.
  Refusals spend nothing; the exact Wild/Vivid/Primal/Sacred/Rancour cost is split across the main inventory and
  personal stash and commits with the item atomically (new non-item recipe families not yet tried in the client).
  Reforges need an identified rare, augments a non-influenced item.
  Uniques, unmodifiable items and a recipe of the other game mode (GameMode 1 not in Ruthless, 2 Ruthless only) are
  refused, and RancourCost charges Crystallised Rancour (these rules not yet tried in the client).
  Automated tests cover raw rows/costs, every supported operation family, payment, insufficient funds and save
  rollback; station, window and the request were confirmed live.
  See [21](../docs/protocol/21-hideouts.md), Horticrafting Station.
- Atlas passives (3.29.3d) affect Abyss families, pit rewards, density, experience and Depths, Bestiary family rolls,
  modifiers and altar consumption, extra Heist caches, contract jobs and targets, and Ultimatum waves and rewards.
  Guarded Hoards spawns sulphite guards and The Price of Progress resolves Doomed Spirits at mortar impact.
  Trial of Glory can upgrade the shared offering. Grasp the Past applies Lucky to Memory Strand counts.
  Vaal side areas can roll Alluring, stronger bosses and duplicate vessel rewards. Lucid Dreams removes
  corruption and random mods. The opener can craft an unvisited entrance and its roll survives re-entry.
  In 3.29.3d a Chance Orb made Bane of Chaos. Atziri's vessel awarded The Adorned.
  Cache contracts, blueprints and Whakano’s stock use the client’s per-job minimum levels.
  The Dutiful Soldier brings Huck to the first cache even when a guest opens it. Two clients verified the same
  companion, encounter blockers, Faith in Arms and the map's Memory Influence density in T16 Dunes.
  Regular contracts, story contracts and Grand Heists run through hiring, infiltration, lockdown and extraction.
  Each revealed wing keeps its own crew, rewards and alert. A shared wing paid each player once.
  Two 3.29.3d clients cleared all six story finales. Kurai executed either surviving twin, including after a reload.
  A solo final-round challenger travels to the Tower of Ordeals with the selected modifiers and banked rewards.
  The entrance portal returns to the original altar. Leaving before victory forfeits the stake.
  The Trialmaster base chance is estimated at 3% in level 81+ areas. All four Ruin tiers select guard families
  by seed. Six guards use special attacks, with dagger stacks inferred from the two Ruin clone strikes.
- Generic 3.29 maps, first slice (2026-10-27): `MapKeyTierN` items serialize their MapKey component and `/item Map
  (Tier N)` creates one; the map device accepts them and uses `MapKeys.dat` for the tier. The native hideout Atlas
  window (S→C 0x7b kind 0x2b) shows the four starting layouts; a node click (C→S 0x00e7) selects one and Activate opens
  it. Every character has the epilogue quest flag `EndGameAvailable`, without which the client refuses Atlas activation
  (until Kitava earns it, only in a hideout and the maps, so the Epilogue's gates stay shut; checked offline).
  Live 2026-10-29: selecting Estuary opened Estuary; Cells is the default.
  Monster map drops use a local approximation. Previews preserve equity, and final bosses roll each reward once.
  Tier 14+ map bosses roll the base 3% Shaper/Elder Guardian and 2% Conqueror map drops ([maps](../docs/game/maps.md)).
  Atlas passive tree foundation (2026-10-30): the three saved presets are sent with their node lists and point budget
  (S→C 0x3d); C→S 0x3e/0x3f allocate/refund nodes and save them; `/atlas_tree` opens the tree and
  `/atlas_points <n>` sets the dev budget. Live: with 30 points, three "Map Drop Chance" nodes allocated and the
  client updated the tree; the presets are saved. The budget now comes from the Atlas's maps: one point per normal
  map's bonus objective, up to 100 (#382), derived at login/area entry from the saved bonus set and awarded on the
  completion that meets it. A fresh save earns its first normal map point with its first bonus objective. The server
  holds the Atlas graph (client.db `passive_graph*`, graph `atlas`) and refuses an allocation off the graph, of an
  icon-only node (the masteries), or not touching the start or an allocated node, and a refund that cuts allocated nodes
  off from the start (`AtlasPassives.CanAllocate/CanRefund`; not yet tried live). A save's old nodes are kept
  as they are. A preset with unavailable nodes keeps its saved allocations and is read-only until it can reload.
  The active preset is saved (module data `atlas.active`), picked with a tab (C→S 0x2a8) and sent last
  so the client ends on it; the lists are sorted; the budget adds node-granted points (Unwavering Vision). A refund
  spends one respec point (`atlas.respec`, starting at 0) and an Orb of Unmaking (Kirac's shop) grants one
  ([15](../docs/protocol/15-progression.md) §2; not yet tried live). Trees II and III unlock at 50 and 100 completed
  bonus objectives (the 100 regular maps; not checked live) through league flags 329-332, per character; a locked
  tab is refused. A map's area stats take the active preset's
  nodes (HardMode vectors in a HardMode league) composed by the tree's own rules (`AtlasStats`: Wandering Path, Grand
  Design, Unfettered Concentration, mod effect per mod and per fragment), with rarity-gated packs and Meticulous
  Appraiser resolved in the list; the vital/deadly keystones' monster life and damage, the map's card and scarab
  drop factors and the scarab-type weights (ScarabTypes: the Carapaces' `MoreLikely`, `DisableDrops`) act ([maps](../docs/game/maps.md); offline only).
  Monster kills (ordinary, projectile and minion) use the map's Atlas drop-chance, no-map-drop and tier-upgrade rolls when selecting map-key loot.
  The selected layout is kept in the character save (an AtlasNode Id, `CharacterSaves.SelectedAtlasLayout`, chosen with
  `/atlas <layout>`), and a restarted Gateway reads it back instead of resetting to the starting node (#382). Generic
  maps use their tier as the area level (tier + 67). Layouts marked for a specific item require their designated map key or named map, and special map keys are refused on ordinary layouts.
  Atlas progress (2026-11-29): killing the map's final WorldAreas boss completes its AtlasNode, shared per
  account and league (migrated from legacy saves); S→C 0x1a4 and one chat line mark it the first time only. Area entry
  sends one 0x1a3 carrying saved completed maps in the revealed mask and bonus-completed regular maps in the
  bonus mask so uncompleted maps stay fogged and uncounted,
  with each Voidstone corner revealed by an adjacent completion or a socketed stone (Eater and Exarch verified live),
  along with the 0x3d presets and 0x3c tree names before 0x21, so login does not announce every saved map. First map
  completion also grants league quest flag 295 (`CompletedMap`) so the Atlas opens zoomed out to scale 0.5. A completion
  re-sends 0x1a3 right after 0x1a4 so the Atlas and portal labels update without an area change. Map-device rarity and
  corruption qualify a separate, one-time passive point and objective count ([21](../docs/protocol/21-hideouts.md)).
  Local mod support: appended normal, unique and eligible recipe-backed Atlas nodes can complete through their
  world areas. The stock masks keep their existing size; saved appended completions are sent as 0x01a4 after
  0x01a3. An in-area refresh can repeat a client completion notice for a restored node.
  Atlas passive gold respec (C→S 0x3f gold flag and 0x40 Refund All via Kirac's Atlas Respecialisation), preset
  renaming (C→S 0x2a7 / S→C 0x3c), free resets (0x3d bit 0 / C→S 0x41) and 0x129 → 0x91/0x12a replies are wired.
  Scrying Orbs carry their source map into the Atlas. Applying one changes the destination map’s divination-card pool. An Orb of Scouring clears the link.
  Scrying Orbs drop only from the final map boss on completing a Tier 14+ normal map with Altered Prophecy
  allocated (4%, none in Ruthless); they are not global drops.
  Incremental Voidstone deltas (0x1a5), Primordial Altar HUD ruleset 99 (0x1d header + pre-0x21 0x2c9 sub-id 0
  snapshot; fresh-entry empty snapshot verified live in 3.29.3d; non-empty altar re-entry pending), and 0x18/0x1d5
  Atlas notifications (live check pending) are wired.
  Map device activations forward eligible primordial boss options (C→S 0xd8 index) to `map_atlas_primordial_boss_influence`
  and handle Memory Line (C→S 0x297) and Maven Invitation (C→S 0x298) receptacles.
  `/atlas_complete <map | all>` and `/atlas_reset` (dev).
  Live: 0x1a4 for Chateau showed it completed and opened Springs and Arachnid Nest; a native Beach boss kill also sent
  the completion and refreshed the Atlas state. Voidstones, map stash placement and official drop pools remain open.
  All 133 exposed 3.29 Atlas maps (110 normal, 23 unique) are server-generated (`server_level_areas`, including
  Colosseum and Marshes with verified seed-1 fallbacks and 64-seed retry budget), with multi-gate same-room portals
  (Forking River, Laboratory) and overlapping room-authored doors (The Twilight Temple) resolved (`AreaExits`; verified
  live in 3.29.3d).
  Code: `AtlasCatalog.cs`, `AtlasPassives.cs`, `AtlasProgress.cs`, `MapDevice.cs`, `ItemDrops.cs`, `InstanceItems.cs`.
  Docs: [21](../docs/protocol/21-hideouts.md), [re/013](../docs/re/013-atlas-progress.md), [maps](../docs/game/maps.md), [05](../docs/protocol/05-inventories-and-ui.md).
- Twilight Temple guard rooms unlock either wing. Caer Blaidd's guardians each open their own gate.
- Portal Scroll and the Portal skill (its 2.5 s cast): outside towns and hideouts a portal opens beside the player,
  replacing the previous one; from a map it leads to the hideout, anywhere else to the last town.
  That town or hideout gets a portal back, which brings the player to the portal's cell of the same instance;
  the town-side position uses the fixed layout anchor, independently of the latest arrival entrance (automated check);
  the town side checks that Auth still has the destination instance; there the portal stands again (`OpenTownPortal`, `SpawnTownPortals`, `OpenPortals`;
  a map's portal gets no portal back: an entry through that map's device portals arrives at it, also after a death, and it
  replaces the map's own portal back there, #1002;
  while the server runs, being tested 2026-10-23).
  Code: Gateway (`UsePortalScroll`, `UseMapReturnPortal`).
  Docs: [21](../docs/protocol/21-hideouts.md) §5.
- Hideouts and progression unlocks (2026-11-29): fresh accounts start with zero pre-granted quest flags or league quest
  flags (no World panel hub pins, no hideout, no crafting recipes beyond the 15 defaults, no Map Device).
  Scion is playable from the first login. Freeing her in Act 3 still grants the achievement. Personal hideout
  access unlocks account-wide via Act 2 *"Safe and Sound"* (`hideout1`: clear `HideoutForest_Claim` in The Dread Thicket
  and talk to Helena), and the 29 discoverable gameplay hideouts (`UnlockMtx IS NULL`) unlock account-wide when cleared;
  the 75 MTX hideouts become selectable only after unlocking a personal hideout (`0x01f6` still always sent, empty when
  none unlocked, to avoid the `0x142174267` null-vector crash). Guild hideouts require guild membership (`HaveGuild` 2),
  personal hideout unlock, and explicit Leader/Officer creation (`HaveGuildHideout` 1033, `IsGuildLeader` 1034, `0x0185`
  / `/guild`). Crafting Bench recipes unlock per-league via 139 clickable world `RecipeUnlockObjects` plaques covering all
  130 gated `RecipeIds`. The plaque moves from state 1 to 2. The flag update (`0x02bc`) shows the recipe name once.
  `CraftBench` validates the unlock server-side.
  Hideout Map Device (`UnlockedMapDevice` 350), Hideout stations (Horticrafting `880`, Heist Locker `734`/`736`, Wombgift
  Locker `533`/`636`), and Hideout NPCs (Nessa removed; Niko `68`, Kirac `353`, Lilly `1163`, Einhar `112`, Faustus `683`,
  Eagon `1493`) appear only once earned. The 5th and 6th Map Device slots (`6`, `7`) unlock
  from completing a non-Valdo T17 Nightmare map and *Maven's Invitation: The Atlas*
  (LQF `983`), enforced server-side on placement and activation.
  On area entry, both map inventories use the restored Atlas progress to block only the slots still locked.
  Currency Exchange (`/exchange` and Faustus, 10 default order slots) unlocks per-league from Act 6 (`2_6_town`).
  Legacy pre-PR saves backfill earned unlocks from saved progress evidence without pre-granting anything on fresh
  accounts.
  `/hideout` and `/hideout <name>` (C→S 0x16 command 45) work only from a town, a hideout or a non-combat hub, and are
  refused elsewhere with S→C 0x0018 `BackendErrors` 333 (`0x014d`, `CantChangeToHideoutFromHere`,
  "You can't go to this area from here."); the World panel's Hideout button (C→S 0x17a,
  accepted only while the area waypoint is in reach) and waypoints still travel from any waypoint. It takes the player
  to the hideout (its own instance, seed 1) next to its waypoint once unlocked; its Waypoint (with HideoutDoodad data),
  Stash and map device come from its
  decoration (`scripts/re/atlas hideouts` → `data/hideouts.json`); the HUD shows the Edit button (`CanEditHideout`,
  `HideoutJukeboxEnabled`, `ThisIsMyHideout` projected dynamically in own hideout);
  the map device can be clicked and opens its window (S→C 0x7b kind 5);
  maps go into its slots (dragged, or Ctrl + clicked: C→S 0x00e4 in and 0x00e5 out, live 2026-11-15), Activate
  (C→S 0x00d8) checks them (maps and map fragments only, one map), consumes them and
  opens up to six portals into one shared instance, subject to the map's portal limit (the one taken
  stays gone); a click on a run whose instance has expired (six minutes after its last player left) closes the run and
  its remaining portals and says so in chat, instead of spending a portal on a transfer that cannot arrive (2026-11-18);
  guests share that portal pool, map rules and return destination, and see the owner's saved furniture.
  In Karui Shores a guest can select the owner's personal portals through party travel. Two clients verified
  simultaneous entry, access revocation on leaving the party and guest arrival after the instance expired.
  Visiting another hideout preserves the visitor's own home; only the owner activates its device or edits its furniture.
  A visitor sees the HUD's own Leave Hideout button (0x1d B20 = 11), which sends `/hideout`.
  Code: `AreaInstance.UnownedHideoutKind`, Gateway (`UnownedHideout`), `AccountHideout.cs`, `Rules.HideoutClaim.cs`,
  `BenchModule.cs`, `GuildFeature.cs`, `CurrencyExchangeModule.cs`.
  `C→S 0x17a` resolves named online targets for party members, friends and `0x179` invitees (live check pending).
  The instance keeps the map's level and mods for its whole life (after its last portal or another
  activation, and for guests); 0x1d sends the map's area stats (its mods, tier and atlas) and the Gateway generates
  the level and applies the mods with them, the tier's more monster life and damage included;
  `An Audience With The King` uses its native recipe to open the Crux of Nothingness by itself,
  rejecting extra inputs before consumption (verified in the 3.29.3d client with both inputs preserved); in the map, a
  portal back to the hideout, the map's own monster packs (Maps.dat) and its boss arena
  gates (teleports); `/league_flag`, `/hideout_keys` (dev, answered in chat).
  A run whose device instance is gone (a hideout's instance expires six minutes after its last player leaves) moves to
  the instance the character enters, so its portals left stand at the new device (2026-11-18).
  A click on a portal back into a hideout or town whose instance expired enters a new one of that area, by its
  device, instead of a transfer that was refused (2026-11-18).
  "Resurrect at Checkpoint" from a map whose hideout instance is gone enters a new instance of it by its device, not
  a refused transfer that left the dead character in the map (2026-11-18).
  Code: `HideoutCatalog.cs`, `InstanceHideouts.cs`, `WorldAreaHideouts.cs`, Gateway (`WarpToHideout`,
  `SpawnHideoutDoodads`, `UseMapDevice`, `ActivateMapDevice`, `UseMapPortal`), `MapDevice.cs`.
  Docs: [21](../docs/protocol/21-hideouts.md).
- Port tracks all five forms of Unravelling Horror, including Twinned runs ([maps](../docs/game/maps.md)).
- Map device portal labels (2026-11-14, live): a portal's floating label names its area and appends "(Completed)" once
  that run's map boss is dead (S→C 0x008f flags bit 1, which the Portal component's nametag reads). The mark follows the
  exact shared map run across area changes and guest kills. Every declared terminal boss must die; unrelated uniques
  do not count. A new run of the same map starts unmarked, and existing visitors receive updated labels.
  Live in a Chinese client: after the boss died the standing portals read "<area name> (已完成)", and the logged
  message began `008F02`. See [21](../docs/protocol/21-hideouts.md) §5.

- Olmec's Sanctum central totems work ([maps](../docs/game/maps.md#in-this-server-today)).
  Precinct and Whakawairua Tuahu use their boss rooms, and Whakawairua Tuahu's cliff portal reaches the upper strand.
  Olmec waits for all wings and the Infector for the last wave.
- Hideout editor supports in-place variations (`0x02bc`), mirroring (`0x01bf`), `0x5d` reclaim by record ID, and
  singleton station/NPC placement and skin replacement (verified live in 3.29.3d, including cold re-entry).

## Partly working

- Olmec's four wing doors and late-entry return passed live on production `48530ee95e` with the route fix.
  The newer main integration is checked offline ([maps](../docs/game/maps.md#in-this-server-today)).
- Hideout NPCs use HideoutNPCs.dat (Eagon 1493), unified scenes, plaque 0x0018/icon, 0x015f trackers (live pending).

- Delve_Main embeds Hub/Azurite1_Q and real nodes. Dormant defenders still count. The Blood Altar uses native gates,
  sealing and species-gated recipes. Closing it clears manual beast choices. Full live verification is pending.
- World/hideout hydration, 0x008f header/shuffle, wake keys, Brequel 0x2eb4 (live check pending).
- Enter sync sends 0x02c9 HideoutRules 17 (hideouts), 0x0228 DelveData (Delve/hideouts),
  and 0x027c HeistState (Rogue Harbour/towns/hideouts).
- Legion alert, Betrayal board and Ultimatum HUD state sync ([encounters](../docs/game/league-encounters.md)).
- Abyssal Depths uses interactive ladders in both directions. A live return to Park showed one entrance on re-entry.
  Dedicated boss arenas filter guaranteed Atlas strongboxes and spirits. Mirage projectile kills now
  reach effects that accept kills by the player's proxies.

- On entry, the map device drops expired runs before showing portals to owners or guests (live check pending).
- Allflame: the Lost Ruins rooms place seven corrupted Vaal Vessels each ([03](../docs/protocol/03-area-and-world.md)).
- The Faridun map stats (3.29 data, used by 3.30's Mirage) act where an area has them: Afarud Shrines, Opalescent
  Strongboxes, Afarud packs guarding strongboxes and an Astral-touched map boss (the mod and its Astrally Empowered
  buff). Live 2026-12-16 (robot, 3.29.3d): all four show and act, and so do the boss's nova and astral mines
  (estimated values), the Essence of Desolation, the Tormented Deserter's Faridun touch, Delirium's mirror by the
  entrance and a recreated area's rerolled Sacred Grove. Not checked live: the closed Abyssal Depths, Beyond's extra
  demon, Ritual's Faridun corpses, Blight's Afarud lane, Delirium's Astral spawners and Breach's Astral-touched Vruun.
  A recreated area (`map_is_djinn_recreated_area`) rerolls its strongboxes and Settlers ores on the same spots, and has
  no Jun, Einhar, Alva or Niko mission, safehouse, side-area door or Valdo reward (live 2026-12-16, robot: boxes and
  ores rerolled, no Alva or Einhar mission, no door out, Ritual altars kept).
  Its Eldritch progress counts only while the map's own boss lives.
  In a recreated area, teleporting out of a started Hive Fortress fails it.
  The Mirage's eight Foulborn uniques drop only from a recreated area's Breaches, not from the Genesis Tree.
  Built, not checked live: Breach's Foulborn uniques, Abyss's pit surprises and eye-jewel Stygian Vise, the Deserter's
  Debilitate and equipment-to-gold drops, and the hourglass chance of a recreated area's ores.

- Twinned maps (`map_spawn_two_bosses`) double the area's own bosses, sub-area and layout ones included; uniques
  that map mods add and uniques a room or fight script places later (Olmec totems, Vinktar guardians) stay single.
- Map monster elemental ailment avoidance modifiers and T17/Uber area life and damage curves apply offline.
- [Ultimatum](../docs/game/league-encounters.md#ultimatum) has party voting and personal rewards. Two clients verified
  Inscribed trials in Utzaal, stake recovery, owner departure and shared rune capture through a reload.
  The Vaal City and Temple of Decay Level 1 each have one Ultimatum at the authored altar, without Atlas modifiers.
  Capture circles disappear for each viewer on a round change, defeat or reward claim.
  Checked live on 3.29.3d: the ring and pillars of a stone circle, its fade-out when captured, the range ring, waves
  over the whole radius, and the 3.29 round rewards by wave.
  Monster loot is held during each fighting round and dropped stacked around the altar on successful completion;
  failed rounds forfeit it.
  Checked live: trial corpses sink fully, then are removed. Shared cleanup skips trial-managed corpses and pending
  final loot, and sweeps non-trial corpses and the standalone Trialmaster arena.
  Live combat covered both time stops, the shrine phase, accelerated spear throws and a Stormcaller charge
  through a reload. Probes covered all ten reward categories of 3.29. With forced rolls the client showed
  two identical rings, separate catalyst stacks and a single Glimpse of Chaos in the Tower.
- Ritual guards bind at spawn and snapshot wisp tribute at death. Blood-filled Vessels restore their
  captured counts and exclude fresh splinters. Valuable offers unlock later and deferral cooldowns
  depend on cost. The reward weights and price bands remain estimates.
- Ritual favours have 39–46 offers (cost floor 29, 1 with
  Variable Costs), and `PlaySoundEffect` 249 (`RitualPurchase`) on purchase (offline verified; live check pending).
- Ritual favours sort deferred offers first and then by current Tribute cost (highest first) into the 12×10 grid
  column-major, roll 18-24 base offers scaled by `map_ritual_reward_count_+%` (overflow drops the lowest-cost
  tail), reveal tier-1 at 0/4 and 100% at 3/4, have cost floor 29 (1 with Variable Costs), and send
  `PlaySoundEffect` 249 (`RitualPurchase`) on purchase (offline verified; live check pending).
- Map Device scarabs skip the top (map) slot, and go back to the inventory beside a set that opens its area without a
  map (boss fragment sets, invitations); not yet checked in game.
- The device refuses a map below the node's tier (T16 with a Voidstone), no bonus objective below it; Astrolabes and
  Memory Threads are refused on Nightmare and unique nodes. With a Voidstone acquired, Standard completions also
  complete every normal and unique map node of the same or lower tier, with bonus objectives and points when the run
  met its own bonus, announced node by node ([maps](../docs/game/maps.md#in-this-server-today)). In 3.29.3d, picking
  up a stone without socketing it and carrying one from an older save both qualified. A corrupted rare Strand with
  the stone removed granted 16 catch-up points. Repeating the same grant and relogging did not duplicate points.
  Separately, the 10 unique map points count the completed unique maps, capped at 10
  ([PoEwiki 3.28.0](https://www.poewiki.net/wiki/Version_3.28.0)). In 3.29.3d (build 328228), a unique map completed
  without a bonus added one point, and a catch-up gave 10 points at 10/10 Unique Maps. A save at 10/10 with no points
  got 10 on relog, and an Altered Distant Memory at 10/10 added none. Not checked: the completion notice lines and
  any comparison with retail.

- **Settlers of Kalguur / Kingsmarch (`Modules/Core/Content/Settlers`, verified live in 3.29.3d):** Karui Shores
  Johan/Faustus intro & tutorial quests, native `kingsmarch.arm` `0x02bb` hub (349 objects, zero client patches),
  ruleset `0x9b` town/workers/production/shipping/mapping/disenchanting/dual-mode recombinator, all 6 map ore/dust
  encounters, Lost Shipments, Kalguuran Scarabs, Refiner's Bargain, Prospecting Astrolabe integration, 3 boss arenas
  (Black Knight, Admiral Valerius, Sasan), SQLite persistence (`settlers_village.sql`), and Waypoint tunables
  (`settings.json`, retail `1.0` defaults); see [30](../docs/protocol/30-settlers-kingsmarch.md).
  Kingsmarch buildings and props block walking along their model hulls (verified live in 3.29.3d).
  Map devices show their reward icons independently (verified live).
  The recombinator keeps fractured mods only from the base item and clears intangibility.
  Placed Recombinators in your own hideout open the Recombinator window after walk-up once unlocked (live in 3.29.3d).
  Reward claims check page and item, Rog tracks the full queue, and each map device keeps its own funded time.
  Production finishes input boundaries, preserves unprocessed time across saves, and suppresses unchanged snapshots.
  Worker, farm and treasury commands settle older production in bounded batches before applying their changes.
  Ctrl+click moves items into and out of Rog's disenchanting (`0x0109`) and the map devices (`0x010a`); `VillageRules`
  (`0x9b`) attaches globally across all zones so live Kingsmarch town state and toasts work everywhere.
  Toasts use `ToastKind` event IDs; hub states set `Overridden` and reconcile boss rescue portals on hub entry.
  Mining/smelting spill unused capacity by `JobType` in table order; mapping rewards pop per `run_id`.
- Act 11 Atlas endgame progression (verified live in 3.29.3d): unconditional endgame flag bypass removed (kept as
  `/atlas_unlock`), Karui Shores War Room Map Device works for `a11q1`, and Eagon stands in hideouts once unlocked.
  `0x01a3` carries Tangle/Cleansing 28-map counts and sections `0x04` (Maven witnessed), `0x08` (Memory Lines), and
  `0x10` (Astrolabe Shaped Regions); `0x01a4` bit `0x04` marks incremental witnessing.
  Sirus, Maven, Cortex, Shaper and Uber Elder kills save the league flag for their Unleashed recipe.
  Entry also restores it from prior completions. Shaper and Uber Elder need matching kill evidence on their shared node.
  Eldritch and Memory bosses retain their existing quest unlocks.
  Kirac keeps each ready invitation in its slot for crafting and activation across repeated visits.
  Completing a Maven invitation or carrying The Maven's Writ unlocks her boss encounter in the Map Device.
  Maven invitations stand the witnessed bosses' arena copies in waves (Atlas invitation run checked live); she heals
  and guards witnessed map bosses (party carrier, Elder guardian, multi-form: agent client runs only, not live).
  Memory Lines follow the client’s seeded Atlas path and repair invalid saved paths before area entry.
  Eagon's Map Device holds the line's next map, to craft before activation, with scarabs beside it. A line of two maps
  and its final encounter ran live on 0.10.0-beta; an unidentified corrupted map is checked offline only.
  A stage-four Memory Tear drops one weighted Memory Line currency once; tear state persists across reloads.
  Rose Petals stay scoped to the Memory map instance, never showing in Hideouts, Towns or non-Memory maps.
  Memory Line maps and Originator influence require the three Incarnations in an Atlas map (not checked live).
  Envoy encounters, Maven witnessing and Crucible (`0x7b` `0x52`, `0x0298`, Ruleset 112; the Brine King checked live,
  Varhesh and The Hollow Lady in a scripted client run, the Crucible's held bosses and releases live; other bosses,
  claiming the reward and the Crucible in a party not checked live),
  Eldritch influence packs and
  Altars (`0x028e`, Ruleset 99), Zana/Eagon Memory Tears (`0x7b` `0x42`, `0x0297`), Astrolabes (`0x0075`/`0x0076`),
  Memory Vaults (reward choices persist per quadrant; shaped runs settle on replacement; the Zealot's Vault offers
  Greater Multistrike, Invention Support, Facetor's Lenses, uniques, and level 21/20% corrupted non-support gems
  filtered through `GemSources.DropPool` to exclude graft gems and Call Mercenary, with server-side reward weights;
  offline checks),
  all nine Atlas Books of Skill (138-point retail budget), and Merciless/Eternal
  Labyrinth (`labyrinth_a11`) are implemented. Eldritch Altars broadcast live `AreaStats` (`0x019d`), Eldritch 28-map
  witnessing can advance on first influenced pack spawn (`0x01a3`), `Portals` (`0x008f`) carries all five header
  fields, and socketed voidstones emit `0x01a5` before `0x01a3` on entry (offline verified).
  Eldritch Altars add packs, scale experience and settle boss rewards on the last kill.
  Altars open their choice UI at any click distance and accept `0x028e` without a range check.
  Altar combat downsides reach later-spawned and held-back monsters: random charge removal, covered in frost, hostile
  consecration and the boss hinder aura; the map-choice auras add their elements to physical damage at the attacker.
  Eater/Exarch packs roll data-driven counts and three of eight pack types sampled uniformly, with weighted random
  members, fixed entries and a data-driven pack-boss chance (old Tentacle Mass / Flame Wraith chance modifiers no
  longer affect champions); Altars roll two distinct targets, non-repeating downsides and spawn an Eldritch pack on
  activation. Each cleared influence pack, including those added by altars, rolls a 10% base chance (estimated).
- Normal Atlas nodes with a socketed Voidstone can reveal anomalies in their quadrant from T16 (including
  Nightmare, Guardian and Vaal Temple). Each rolls 5% independently. The opener can run them at level 83
  without a map item. Most consume on entry. River's End, Forgotten Shrine, Gambling District and Manor
  Foyer wait for a reward decision from the owner. Cadiro retains the same offer after closing and reopening.
  The Nameless Seer and Ipaatiki offer 8-13 uniques (retail clip range, persisted; old 3-item saves re-roll);
  Cadiro keeps 3.
  Planned Heist generates a Mansion wing. Two clients entered all four invited safehouses guest first,
  completed the leader encounters and collected rewards without changing the saved boards. The Caravan
  routes survived a module reload. The Court of Chaos accepted a unique and unlocked individual troves.
  At Lake Islet both ways of choosing an item cleared the pair and saved the selection.
  See [maps](../docs/game/maps.md#atlas-anomalies).
- Vaal Temple Map: 10 extra Vaal Vessels (three normal guard packs and a Vaal side-area boss each), corrupted drops. The
  corruption implicits add one Exquisite Vessel with rolled `ChestSupporterVaal` mods and corrupt unique drops.
  See [21](../docs/protocol/21-hideouts.md).
- Hideout template export and import (`0x0213`) save and restore doodads and music per account; live check pending.
- Crafting bench close (`0x02b1`) and Horticrafting quick-move (`0x00f8`) update bench balance and slot state.
- Guild hideouts (`0x7b` `0x22` arg 1, `0x1f2`/`0x1f5` guild bit, `0x254` bit 15, `Hideout2`): offline verified.
- Smuggler's Caches in maps: area modifiers can add caches, scale Rogue Markers and Blueprint chances as caches open,
  and drop fully revealed Blueprints. Guarded caches open after their Heist patrol is defeated. Open caches stay open
  on re-entry. Map monsters drop Rogue's Markers only while the map has a Smuggler's Cache (not campaign or maps
  without the encounter); the hardcoded map-monster rate/stack curve moved to `loot_constants`.
  Every cache drops at least one regular contract; Atlas and league scaling only add more (not checked live).
  From level 50 each of those contracts can be a blueprint instead, not beside it (the 15% chance is ESTIMATED).
  ESTIMATED: below level 48 (Act 6 caches at 45-47) the contract is a Bunker or Underbelly at the area's level.
- Heist quest contracts (not checked live): after the Trial Run each cache drops one open quest contract (not one
  held or completed). A finished chain's unique finale drops from caches as a
  separate low roll beside it, never inside a heist. The 4% finale rate per cache is ESTIMATED, as are equal weights
  between open chains.
- Rogue Harbour: NPCs and stashes at room cells. Heist screens open (0x34–0x36). A Rogue's Marker opens a portal;
  the dock Gondolier is its waypoint (World panel on click; waypoint arrivals land beside him). Leaving a heist
  through its exit (retail's Heist portal) lands outside the mission portal.
- Rogue Harbour supports rogue recruitment, equipment, blueprint reveals and crew planning. Adiyah charges
  once on entry. A taken target falls beside its case as contraband to pick up (not checked live). Faustus buys
  secured targets. The Catch unlocks the trinket slot in a Grand Heist.
  Rogue perks scale with the job level (Huck: his highest job) and double on "Rogue Perks are doubled" contracts.
  Solo, the owner's death in a wing before lockdown drops the contraband; in lockdown it deletes it and loses the wing.
  Rogue gear drops from mission monsters at an ESTIMATED 5% of the currency drop rate (no published figure).
  Whakano sells ten regular contracts and nothing else, at the character's level up to 83, refreshed on level-up.
  Ctrl + click (C→S `0x00fa`) moves a contract into Adiyah's empty contract slot and back (not checked live).
  Offline checks cover Heist planning packets, wing stats, lockdown timing and extraction dialogue.
  Two 3.29.3d clients completed contracts and Grand Heists in Standard and Ruthless. Reward rooms matched
  each mode. After a reload, extracted gear kept its sockets and links and both players received separate XP.
  A cracked case survived a guest-first return and the leader extracted one reward without paying again.
- Heist wings (not checked live): tile doors stand closed with their state machine and block their model's Hull.
  A click opens a plain door; a job door needs its hired rogue. Opened doors keep their leaves solid from the open
  animation's remove_blocking event on, stay open on re-entry, and escape-route security doors close at lockdown.
  The rogue walks to the job, plays its HeistLockPick-action skill under the client's progress bar, and a hit sets
  the job back 2 s. A room's job walls (Demolition, Brute Force, Engineering bridge) block their model's Hull until
  the job is done. Chests raise the alert by HeistChests.Weight as the client previews it.
  The escape route ladder shows its minimap icon. The harbour mission portal plays its opening and closing animation
  and can be re-entered; a Rogue's Marker portal closes once used.
  Signing takes the contract and its Markers; the portal stays across leaving the harbour and a relog.
  A wing starts with its map revealed. The alert bar keeps its level at the entrance and is hidden outside wings.
  Chests open in place and drop their loot at their model's drop_loot event, else like ordinary chests.
  Chest item counts, unidentified gear, gem quality and essence/oil stacks: Estimated from retail samples
  (not checked live).
  Rogues sit at their max job levels (3.27+); contracts grant no rogue job XP and send no 0x0277 line.
- Tier 17 Marked for Death follows rare/unique kills; monster impales detonate on the fifth stack (checked offline).
- Map Delirium Mirror: native fog, reward bars, extra Atlas completion reward types, all five scarabs, Mania
  depth/counter growth, Paranoia types, Neuroses bosses/kill types, Delusions found-map enchants, shared reload/reentry
  and single payout ([boundaries](../docs/game/league-encounters.md#delirium-scarabs)).
  Map bosses drop only the small-cluster uniques (The Siege, Kitava's Teachings, Natural Affinity, The Interrogation,
  The Front Line, Calamitous Visions, One With Nothing).
  Voices and Megalomaniac stay Simulacrum-only (12-19).
- Map Delirium Mirror monsters take one Touch kind, Vengeful Blast, Grip, Bones, Stalker and Pack/Gang, Spatial
  Distortion, Banishing Flame, Crushing Terror, Cascading Storm, Vengeful Chase, Skyfire and Soul; not checked live
  ([modifiers](../docs/game/league-encounters.md#delirium-scarabs)).
- Delirium 3.29: Omniphobia/Kosis scale with deliriousness, Astrolabe fog scaling, and Kosis shield/beam.
- Simulacrum and mirror rewards include Labyrinth and leave out Legion and Abyss (not checked in the client).
- Delirium reward pacing: Simulacrum pays one reward per active reward type per full wave (4-7, average 5.4 across
  the fifteen waves, matching the 5-6 tile-progress estimate), and the Mirror's tile goals are `45 + 20n` (about 20
  items on a 600-kill full map instead of ~60).
- One rule keeps retired Delirium Orbs out of the mirror, Simulacrum and Harvest; none drop in delirious maps.
- Map rewards apply Skittering Darkness, Votive Hoard, Corrupted Gaze, Legion chest spreads and Unending Nightmare.
- In Ruthless, two players kept Mirror fog without reward tiles through reload and re-entry with Unending Nightmare.
  Without the keystone the same party saw matching tiers and one payout with Simulacrum Splinters.
- The fog pauses for strongboxes (5 s), Essence fights, hurt red beasts, and Blight/Research/Legion encounters.
- Fog monsters' less damage taken = deliriousness x0.8 unique, x0.9 rare, x0.96 normal, x1 magic up to 96% (poewiki).
- The mirror's living fog monsters leave the area when the encounter ends (robot-checked).
- Campaign Delirium Mirrors from act 5, not for level 72+ below area level 65; no cluster jewels or Splinters there.
- Nightmare maps apply their levelled hexes and present active map hexes as HUD buffs while in the map.
- Some Nightmare-only mods apply ([maps](../docs/game/maps.md#nightmare-map-mechanics)).
- Monster hits use the player's Marks ([maps](../docs/game/maps.md#monster-hit-modifiers)).
- Labyrinth Hazards: pop-up totems with Temporal Chains, +50% damage taken and movement-skill damage auras; they
  revive after 6 s and give no rewards. The three shield variants protect nearby monsters while alive.
- Nightmare maps support Searing Runes and Shaper-Touched rares. The Maven follower remains open.
- Nightmare maps take only Chaos, Vaal and Delirium Orbs, chisels and Wisdom scrolls; corrupted ones take none.
- Unidentified non-unique maps: +30% item quantity, explicit mod lines hidden ([maps](../docs/game/maps.md)).
- Map and Atlas modifiers govern scarab drops, monster combat and player recovery, skill area, defences, accuracy and aura effect.
  The Tier 17 block, suppression, monster Energy Shield and recipient curse modifiers are checked offline.
- Red-map modifiers: Thorns can be evaded and blocked; monster buffs, maim and hinder on hit, Enfeeble,
  no Exposure, curse-immune monsters reflecting hexes, map experience gain and the corrupted mod effect implicit
  ([maps](../docs/game/maps.md)); checked live.
  Multifarious maps add three pack kinds to the area.
- Channel and Waterways use walkable arrival and portal anchors on generated layouts.
- Nightmare map flask meteors can damage companions without sending an ActionHit from an effect with no Actor.
  A live Ziggurat run with a mercenary completed after 57 meteor warnings.

- Legendary maps: a unique map opens its own area (`UniqueMaps.WorldAreasKey`, by its name word) (#1092).
  They are world.db `unique_items` on their 3.29 base (`MapStashUniqueMapInfo`) with poewiki's fixed mods, which act.
  The client finds the area from the Base visual identity (`UniqueMaps.ItemVisualIdentityKey`, MapKey `0x1424b4d80`).
  A unique map plays at its key's tier (tier + 67, its tooltip's Monster Level); level override mods set it.
  Atlas map drops are a unique map 0.67% of the time (our rate), by `unique_weights`, on the dropping map's tier key.
  Unique areas without packs of their own use their base map's (`Maps.Unique_WorldAreasKey`) and the pool.
  Pillars of Arun's packs stand on all of its islands (no bridges).
  Player curses, corrupted drops, chest rarity, boss bonus drops and the monster shock/ailment/curse stats act.
  "Area contains many Totems" (Whakawairua Tuahu) adds one or two support totems to each ordinary pack (our pick).
  Every completed run sends 0x1a4, which the client shows as "{0} (Complete)", also for a map done before.
  Doryani's Machinarium: its three carts roll on their rails while a player stands in their circle.
  The rails' spawn controllers wake their spawners' monsters, each spawner once.
  Each cart's arrival enables its arm's fire, cold and lightning buttons.
  The Apex Assembly rises once all three arms are augmented and drops the matching Doryani's Delusion.
  Its augments are ours (no arm skills here): laser element damage, the minion element's Shadow Minions, slam ground.
  The Coward's Trial fights its floors as waves at the rooms' spawners: 6 a floor and one per extra-wave mod.
  A wave has 5 monsters and one more each wave, and a floor's last wave brings a rare Necromancer (our sizes).
  Oba's Cursed Trove fights its five rooms under Oba's timer, and its fifth room completes the map.
  The rooms' planned monsters and essence monsters rise one level per room after the first (essence not checked live).
  The treasure room's two Ornate boxes roll their mods at area level +5 (not checked live).
  Strongbox contents and guards, and Tormented Spirits, keep area level (not checked live).
  Doomed is removed after the fifth room completes the map, and the countdown is kept over a reload (`UniqueMapFloors`;
  seen live over a same-map reload).
  Each floor's way on opens once it is clear (`UniqueMapFloors`).
  Oba's treasure room has its two rare Ornate and three unique strongboxes.
  `MapModExtras`: map ground patches, restless dead, boss experience, flask charges every 3 s, random ailment immunity.
  It also applies random hexes on melee hits and Vaults of Atziri's no monsters.
  Cortex's Venarius takes no damage until his descent (3 s) ends.
  The Synthesis maps' extra mods roll from SynthesisGlobalMods and act, but for the ambush chests and veiled drops.
  The fractured drops' 1% base chance is our estimate.
  Live 2026-12-07 (3.29.3c, `logs\` checked): The Apex Assembly rose visible and dropped its Delusion.
  All three Machinarium carts were delivered without stalling, and none of the 37 spawn controllers fired twice.
  The Coward's Trial's floor 1 ran its 8 waves with the Necromancer last, cleared and opened its way on.
  Venarius took no damage before or during his descent and died after it.
  Repeat runs sent 0x1a4 ("completed again") for Machinarium and Cortex; Oba's Cursed Trove was checked live earlier.
- Shaper Guardians run their arena hazards and adds ([game/maps.md](../docs/game/maps.md#shaper-guardians)).
- An Elder Guardian map's boss is seized by the Elder (`ElderAbsorb`), who opens a shared ElderPortal to the guardian's
  arena (direct-entry level/modifiers from the parent map). The guardian breaks out of its cocoon; at 66% and 33% the
  Elder moves it and every party member to the next platform (late joiners and resurrects follow). Its death plays the
  Elder drain; the 66/33 thresholds are not in the client data. A module reload cleans the scene and retries it.
  Code: `ElderGuardianMaps.cs`, `ElderGuardianArena.cs`, `ElderGuardianShared.cs`.
  The atlas "additional Watcher's Eye" chance adds one roll when The Elder himself dies (`KillRewards`), not in the
  guardian arenas. Not checked with a real client.
- The Shaper's Realm Nexus opens each return portal on a boss kill and the way to the Shaper after all four.
- Valdo's Puzzle Box (Atlas module, `ValdoMaps`): right-click opens a foil, rare Valdo Map (tier 17, level 84) from
  world.db `valdo_box_outcomes` (poewiki's trade-observed outcomes, weighted by the reward's `unique_weights`), with
  4–7 MapSupporter modifiers and a 25% Void modifier (G). The device opens its layout without the Atlas tree; 90% of
  monsters and every rare/unique dead raises a Singular Reliquary holding the Celestial foil unique and completes
  Valdo's Oubliette (live 2026-11-27: box, mods, name/layout/reward lines). Of the modifiers, the "contains …" bosses,
  inhabitants, extra packs, extra random mods, rare-mods-on-kill, guarded Smuggler's Caches, Incursion architect
  possession, player instability, Sirus storms, Union of Souls, roaming Hexfields, Creeping Agony and Ruinous Ghosts
  (seven Ruin fails the reward) act. Meteors, Maddening Tentacles, volatile cores, reviving packs,
  animated weapon drops, Corrupting Tempest and Lethality are active. Other apparitions, Maven,
  the fatal timer, portal decay, solo mode, Void on
  death and league-completion requirements do not.
- Reliquary vaults (Atlas module, `ReliquaryVaults`): the Voidborn and ten pinnacle boss keys open a Relic Vault
  that drops one foil unique (the Ancient, Timeworn and Vaal vaults stay empty).
- Divination Scarab of Pilfering: default bosses steal cards, gain per card, heal, and return them stacked and doubled.
- Named scarabs: Multitude adds Atlas packs and Evolution promotes normal packs during map population.
  Adversaries' paired rares, Domination/Cloister, Ambush, Essence and Terrors use retained population.
  Bestiary's additional red beasts/family lures/Shadowed Crow/capture copies and Sulphite's owner yield/Fumes.
  Delirium, Shaper/Elder influence, Legion, Abyss, Mercenary, Expedition, Incursion, Betrayal and Pandemonium inputs
  use their existing encounter paths
  ([encounters](../docs/game/league-encounters.md)); remaining families still report provider diagnostics.
  Resplendent Tempests and Wildwood Wisps apply typed effects and rewards; unexported curves use replica balance.
  Terrors' boss kit skills inherit map damage, speed, projectile and area modifiers alongside their default attacks.
  Bestiary, Betrayal and Incursion reuse the shared terrain reachability check for encounter sites.
  Bestiary captures and species persist per account and league; itemising a beast is free and restored orbs
  record species; Bestiary zones push progress (`S→C 0x0220`) on entry and the first map capture pushes the prior
  `S→C 0x021b` list before appending the new beast(s) (entry `0x0220` and capture `0x021b` verified live);
  mission identities and claims survive
  module reload, and Einhar
  missions drive the native HUD tracker (`S→C 0x015f` `NonQuestTrackerRecord`, entry and capture count verified live).
  Mission beasts cannot die: their life stops at 1, they are held, and 1.8 s later the capture, harpoon and loot come
  together; the beast is removed 6.8 s after the net (official capture). The netted beast carries the trapped, captured
  and disappearing buffs; Einhar's net throw is not shown yet. Mission beasts show a Bestiary minimap icon until the
  netted beast is removed at 6.8 s (estimated mechanism). Einhar walks after the player (teleports past 120 cells),
  carries Boon of the First Ones (radius estimated) and fights with his shot, snipe, bombs and bolt volley. His -75%
  damage against capturable beasts is not applied yet.
  The Menagerie's Blood Altar crafts every 3.29 recipe of the game mode from the stored beasts (4 per recipe; extra
  results drop beside the altar), supports manual beast selection (`0x021f`) and Ctrl+click item take/place (`0x00ef`);
  the challenges panel's Bestiary book lists, names, releases and itemises them.
  Client checks cover Farric Hellion fire spray, the Farric Ursa ambush and Saqawine Retch corpse consumption.
  In Craiceann's Cove the boss burrows between path markers, emerges, roars and summons up to six
  rewardless minions. The shared burrow state seals the Cove entrance until the boss surfaces.
  The cave's way back stays available and its unpaired disabled gate stays hidden.
  Killing the boss drains the pool for the instance.
  The seal and drain timing are estimates.
  Selection weights, party capture chance, full-store replacement and Fumes placement retain local approximations
  ([encounter boundaries](../docs/game/league-encounters.md#bestiary-and-sulphite-scarab-boundaries)).
  Essence supports Vaal corruption, Adaptation transfers, low-life enrage, Decay, Toughness (damage-taken, not life),
  the imprisoned pack (mini monoliths release magic guards with the rare), encased preview monsters (+0x104 panel),
  the 3.29 Atlas cluster (CoreLeagues count, additional/higher-tier/max-tier/Remnant/Essence-Rare-Chance rolls, Crystal
  Resonance boss inheritance) and all released rare/daemon behaviours in `Monster/Mods/`: Hatred/Anger/Wrath novas with
  −10% res debuffs and Hatred's chilling trail, Misery's chaos aura (extra stacks on hit) and triggered proximity shield,
  Envy's degen aura and grab, Rage's TrapFireRune mines, Suffering's Frost Bomb (−30% exposure) and on-death Arctic Golem,
  Anguish's Meteor Firestorm and fracturing Fiery Rubble, Dread's chaos Firestorm and Guardian Golem, Greed's blood-orb
  Corrupted Blood bombs, Torment's Ball Lightning, Sorrow's Vortex totems, Spite's Arc and shocked-ground totem, Doubt's
  Flicker/Viper Strike spiders, Woe's Energy Locus, Fear's Charging Corsairs, Contempt's invulnerable chasing Karui
  spirits, Zeal/Loathing/Scorn alternating buffs, Insanity's Storm Call beacons and invulnerable Spectral Spirits,
  Hysteria's Flameblast, 8-Fireball burst, Meteor Golem and burning ground, Horror's 9-circle ice-explosion cascade,
  chilled-ground Maelströms and periodic Endurance/Frenzy/Power charges, Delirium's piercing caustic chaos projectile,
  Explosive Crawlers and on-death insect, Desolation's poison flesh boulder and Remnant of Corruption's slow/physical
  aura and on-death Fleshmonsters.
  Adaptation enhances each essence's difficulty and ordinary loot; its extra coefficient uses local balance (#505).
  A released monster left alive returns on re-entry with its essence spells and drops (not checked in the client).
  Not right yet: crystal/statue visuals (`rig.ao` state-1 shards).
- Twist of Fate rerolls eligible map openings. Paths Not Taken and Plenty use the map's resolved card sources.
- Strongbox, memory petal, vault pile and Beyond demon area cards are rolled from the same sources as monster kills'
  cards, including a Scrying Orb's source map.
- A monster's Massive Shrine aura now updates the life pool, retained maximum life and actor size for new
  observers. If a spirit has marked the monster, its saved stat update is refreshed too. Checked with two
  3.29.3d clients joining the same instance after possession and aura removal.
- Spirits refresh single attacks, boss and Essence kits and Actor skills for current and late viewers, keeping
  skill slots and cooldowns. Live monsters retain the inputs across module reloads. Verified the hit and
  timing of both Massier skills with a T16 Strand boss
  damage/speed modifier and a fresh spawn carrying the same modifiers. Also checked a rare Noxious Crawler.
- Tormented Spirits in maps and the campaign: touch, possession, rewards, the Torment scarabs, the Atlas tree's stats
  and the Idols' once they reach maps (#1091) (name plate update: [14](../docs/protocol/14-monster-packs.md) §5).
  Not yet: the spirits' and Grips' own skills (#1129).
- Beyond in maps (3.29 Scourge rework, #1156): kill-triggered blood orbs (`BeyondPortal1`) merge into pack
  (`BeyondPortal2`) and boss (`BeyondPortal3`) portals for the rolled `BeyondFactions` faction (Demon, Flesh, Pale),
  spawning packs and bosses (K'Tash, Ghorr, Beidat) and shutting down further portals once a boss spawns.
  Tainted currency drops, all five Beyond scarabs (Resurgence, Invasion, Haemophilia, Corruption, base), Atlas passives
  (Endless Tide, Demonic Power map-instance boss buffs, faction notables, Torn Veil, Fiendish Opulence) and Idols read from
  `Game.MapModsOf`. Beyond never activates in Map Device recipe boss arenas such as the Hive Colony.
  Not yet: specialised Beyond boss spell kits and Ghorr's Debilitate on hit.

- Memory Altars offer 28 weighted choices, including boss rewards and five Rose Petal effects on rare kills.
  Each half of the altar shows its choice as text (checked live on 0.10.0-beta).
- Ventor's Strongbox shows its price and reopens. The owner's Divine Orb disables paid opens in this instance.
  Live 3.29.3d checks covered re-entry after payment, a rejected payment, the fifth reward and a repeat click.
  Only the owner can use Lockpick. This free attempt spends all remaining opens, even on failure
  (estimated 50% success chance). The anomaly stays on the Atlas until the box is spent.
- Harbingers in maps (#1157): CoreLeagues spawning, invulnerable avatars with repeat-wave summoning
  (`skill_repeat_count`) and permyriad life loss on wave kills, Harbinger/King-helper/Empowered-Obelisk skills and
  auras (mortars, ball lightning, cold beam, warp flame, minion buffs, curse auras, obelisk damage-reduction and haste
  auras), King Harbinger bosses with helper avatars, Empowered Obelisks, the 11 active 3.29 currency shards
  (full-stack conversion and full-orb upgrades), all four Harbinger scarabs, and composed Atlas/Idol map stats.
  Under a Massive Shrine the encounter still uses 10,000 points. One wave death left 9,802 points,
  displayed as 15,684 of 16,000 life and restored to 9,802 of 10,000 when the aura ended on 3.29.3d.
  Not yet: the flameblast lands once instead of as its trigger cascade, the ball lightning hits once instead of
  zapping as it flies, The Beachhead unique map portal encounter and Harbinger unique piece assembly.

- Map owners can collect and deploy a [buried Sentinel](../docs/game/league-encounters.md#buried-sentinels).
- Expedition in maps, Acts 6-10 and Logbooks supports explosive placement/undo (`0x02ca` `0x02`), detonation,
  biome remnants, all four wild faction leaders, co-op artifact sharing, Astrolabe/Ruthless scaling, and Locker sync
  ([league encounters](../docs/game/league-encounters.md#expedition-incursion-betrayal-and-pandemonium-scarabs)).
  Logbooks (`WA 1810..1824`) activate via Dannig (`0x00d9`, `PortalVariation = 169`, `0x086a` Logbook mode) or the
  `RandomContentLogbook` Atlas anomaly, with 10 subterranean areas, 35 lore entries, Medved/Vorana/Uhtred/Olroth
  bosses, and the Olroth Bloodline Verisium Altar.
  Gwennen (Ward gambles), Tujen (haggling `0x0176`/`0x0177`/`0x0178`), Rog (82-deal crafting `0x0172`/`0x00da`),
  and Dannig (discounted exchanges `0x0173`) persist stock across restarts and refresh via `0x0171`
  ([protocol](../docs/protocol/21-hideouts.md#expedition-logbooks-explosives-and-vendors-3293cd)).
  Map and Act 6 Coast encounters are client-verified; Logbook, subarea, boss and vendor flows need live checks.
  Extreme Archaeology's +200% radius and +100% placement range are folded into the composed area stats that the
  placement preview reads; `ExpeditionEncounter.MakePlan` does not add them a second time (preview retest pending).
  Retail encounter choreography updates cover detonator/warning light state machines, progressive fuse burn-out,
  immediate explosive destroy, persistent radius-scorched poles, staggered buried monster emergence, leader combat,
  in-place chests, wake-zone scenery, completed-area replay, and tutorial flag/voice parity.
- [Incursion](../docs/game/league-encounters.md) architects carry upgrade or replacement minimap icons.
- [Alva and Chronicles](../docs/game/league-encounters.md) on 3.29.3d. Two clients completed 12 incursions across
  four tier 16 maps, including a guest opening a passage, owner disconnect and retry, and a Timelines Chronicle.
  A shared level 83 temple verified guest caches, explosives, owner-only corruption and re-entry after logout.
  Live checks also covered both corruption altars, a vial upgrade, the Omnitect’s shield and lightning walls,
  six portals and re-entry after death. After an owner left mid-wave, a guest killed one phantasm
  and the other seven each exploded once and restored shield. Live checks covered six architect
  chests, a tripled belt implicit and assembly of The Adorned in the inventory and personal stash.
  Tier III rooms also produced two Legion generals, Tempests, parasite eggs, linked traps and
  Atziri’s spell circles and spear volleys. Local probes covered 1,000 saved 12-room cycles
  and 528 empowerment layouts. A failed return packet still left one saved outcome and one payout
  in the two-player probe. Offline checks also verified that interrupted cache openings and departures
  preserved loot and unused kegs exactly once. Room modifiers matched 85 room types in Standard
  and Ruthless, including the separate roaming and possession counts.
  Alva stays interactive at spent sites. The kill bar clears on return, death or area transfer.
  Players can leave through the return portal by the landing. The last player to use it ends the timed room.
- All four Betrayal map missions use the member choice flow ([league encounters](../docs/game/league-encounters.md)).
  Choices left in an area that is gone, after a Gateway restart or its expiry, are made at Jun in a town or hideout.
  Act 9 requests a fort with breakable walls, turrets and healing totems. Siege, convoy and assassination
  reinforcements use level-based groups. A party death during a field ambush, destroyed evidence
  or a convoy's escape fails the mission. Carts stop when the last defender falls. In Dunes,
  a returning owner saw the same positions and facing after the guest stopped Haku’s convoy.
  Jun's Investigation handles all 25 choice actions, including
  reserve replacements, prison releases and changes to division ranks and rivalries.
  All four safehouses have leader fights, member rewards and Ruthless variants.
  A failed board save lets the same area retry its division credit. An offline rollback test verified one credit.
  After Act 9 Highgate, Jun opens raids at the division’s earned level from a hideout or a completed map mission.
  Leaders in level 78+ safehouses can drop a Syndicate Medallion and a veiled division unique.
  Leader and Mastermind uniques use the shared veiled slot helper; veiled rares drop in Acts 9–10 and maps.
  Waiting divisions activate on player arrival; field Jun wakes in range and resolved Jun moves between divisions.
  Board portraits reveal per division without repeating prison turns, and Research spawns an exit portal beside Jun.
  Riker's rank three Transportation chest can add Cloak of Tawm'r Isley (not checked live).
  Research supports Cadiro deals. Rank-specific benches offer socket, card and talisman crafts.
  Fifteen Standard and ten Ruthless rewards use timed crafting supplies.
  Riker's Fortification stash lets the owner take one item.
  Timers, opened caches and Catarina rune progress survive module reloads. Death or departure ends a started timer.
  The four graveyards use the arena's named bounds. Catarina’s staff keeps its release timing across reloads.
  Jun offers her Catarina dialogue after execution.
  Trapped caches cast eight kinds of spells or summon guards. Members use all 49 equipment upgrades.
  Party members share takedown XP and record ranked victories. The owner keeps Atlas upgrades and directs the board.
  In a two-client run the guest entered first, both players charged Catarina's four runes and only the owner
  could execute her for one payout. Research conduits project beams through destructible evidence rooms.
  Both clients saw the beams stop on victory and the caches expire on failure across a module reload.

- Sacred Grove (Harvest): the map rolls it from the composed area stats (Atlas, scarabs, sextants, Idols), on `.dgr`
  and `.tgr` maps; its `link` rooms are a gate each way inside the map instance where the league runs Harvest, and map
  packs stay out of the grove.
  The Harvest module fills 3-4 pairs of crops (Extractor, Irrigator, Pole, Storage Tank, 23 seeds by colour and tier);
  one click hatches the seed monsters and withers the other crop of the pair; they drop Wild/Vivid/Primal lifeforce.
  The `atlas_harvest_*` passives (including Crop Rotation via `atlas_keystone_crop_rotation`: all Tier 1 on spawn and
  per-seed tier upgrades on idle crops of other colours at crop completion),
  the three Harvest scarabs and the Idols' same stats apply, all read from
  `Game.MapModsOf`, except Refiner's Bargain's crops (its monsters drop no lifeforce and nothing else);
  `map_harvest_scarab_more_likely_%` weights the scarab drops (`ItemDrops.ScarabFactors`). Nature's Favour (lucky
  Horticrafting outcomes) is not in the 3.29 Atlas tree (PassiveSkills 3960 has no graph node).
  The memory-line grove (`HarvestLeagueMemoryLine`, or its room in a map) has five single crops of 45-47 mixed-colour
  seeds; Corpse-Grown (Faridun) seeds replace Tier 3 seeds wherever `map_harvest_%_chance_for_faridun_seed` is granted.
  Harvest monsters use staged attacks, including Namharim's traps and ambushes and Janaar's dash and screech.
  Tier 4 bosses in the Overgrown Grove also drop Crystallised Rancour (80% ESTIMATED; not checked in the client).
  Tier 4 bosses drop the Sacred Blossom, which opens `HarvestLeagueBoss`: the soul tree starts Oshabi's five colour
  phases (Orange -> Blue -> Green -> Red -> Orange at 80/60/40/20% life) and their adds, the Root Wall cage held by
  the walls' bodies (sent unblocked); her death sets
  `HarvestOshabiDefeated`, opens the Groveseed Altar (Oshabi Bloodline) and drops her world.db rewards. The 3.13 Heart of the Grove, which rarely puts her in a map's grove, is the mod `harvestheartofthegrove` in LocalExile-Mods.
  Live 2026-11-18 (tier 16 Cage): the gate labelled "The Sacred Grove" leads in and back; the grove needs the client's
  HarvestRules ruleset (listed in 0x1d), without which an Extractor crashes the client once targetable; a Collector shows its
  seed list, one click hatched 23 Vivid monsters and withered the pair, and their lifeforce reached the Horticrafting
  Station. The Sacred Blossom fight records Oshabi's Atlas node once per account and league.
  Oshabi's fight ran in the client from the soul tree to the altar (five colour phases, adds, rewards, Bloodline
  selector). Not compared with a retail capture: Oshabi's state sequence (soul tree progression, interactable, emerge, energy and colour stages, death; her emerge,
  travelling and repeat_fight states).

- Legion (partial): the Timeless Monolith with its timer, two armies in stasis, break-out on damage, release wave and war chests;
  broken-out stasis shells are inert (hidden bar/target stats, server-side exclusion; re-armed via a coalesced
  per-monolith queue on Eternal Conflict, with widened formation spacing and spatially indexed chest breakouts);
  rewards (symbols, rolled drops, splinters, Astrolabe/Ruthless scaling), the scarabs and the Atlas passives.
  The Domain of Timeless Conflict
  follows 3.29: ghosts, revival waves in the control zone, the 100-crystal tracker, the generals' lines and recipe portals. The army
  fills the arena; Aukuna fights mounted and dismounts on the mount's death; Hyrri is her Fish with the rider and water clones;
  Lioneye uses delayed volleys, arrow retraction and a fire circle, and Aukuna chains flicker thrusts.
  Vox shatters shields, Napuatzi sends waves and summons vipers, and Imperial banners buff nearby allies.
  Generals and Sergeants use the S6 combo hooks. Client checks cover scarabs, repeated breakouts, drops,
  crystal redemption and Karui rain, snipe and fire arrow sequences.
  Party visuals need live checks. Retail reward weights and difficulty need calibration.
  3.29: Timeless Splinters only from Legion, no Incubators, no Abyss reward icon (not checked in the client).
  3.29: each General can drop its Exceptional gem (3% ESTIMATED); Enshrouding Crystals only from Generals in maps.
  Enshrouded items can charge across Domain runs and yield a Vestigial unique of the same class.
  Direct transfers dismiss the crystal panel at handoff. The power conversion and rarity weights are estimates.
  Docs: [Legion](../docs/game/legion.md).

- Blight: pump, lanes, Fast-Forward (`0x0264`), the 20 s build countdown (`0x0163` Generic mission timer; estimated for
  3.29.3d), Blight HUD (`0x0266`–`0x0269`, decoded from 3.29.3d readers), all 30
  towers, themed waves/bosses, the pump's loot explosion (lane monsters' drops, summons included, burst stacked from it
  on win or loss; the bank survives a module reload in the instance snapshot and is lost on Gateway restart),
  Blighted/Blight-ravaged maps (`AtlasNode 144` `0xf0bc`), all 9 Scarabs, Atlas passives, a Blighted map without a
  layout is given one when put in the map device or when its window opens,
  Cassia (`NpcUsesLeagueFlags`, completion-gated anointing), anointing (`0x007b` `0x28`/`0x00f4`/`0x026b`), Oil
  Extractor, and spores (live-verified on 3.29.3d for Blighted/Blight-ravaged maps, regular map + Scarab, towers, waves,
  chests, Cassia anointing, and Oil Extractor; HUD live check pending). Lane-end portals and pathway beams show the
  spawn points and trajectories on the minimap (seen in the client on 3.29.3d); at least one lane shows at the start,
  the farthest one in the long chain layouts, and delayed lanes bring their portal, pathway and foundations with them;
  foundations stand beside the lanes at uneven gaps, two for a lane of its own and fewer per lane where lanes
  join (design choice). Lanes wind and side lanes are short; a Blighted map's lanes cross, are 200 cells or longer but
  where walls cut them short, and keep with their 60 foundations around the pump (shapes and distances ESTIMATED from
  footage). Foundations and towers go after the defence, Templar Ingenuity's tower chests stay.
  A lane's reward chests appear at its portal as soon as it is beaten and stay after a defeat. Their type decides
  what they hold (weights ESTIMATED), and the Blighted map uniques drop from the pump. A Blighted map's lanes send
  monsters for the whole timer, and scarabs are refused beside it.
  Opening one reward chest opens nearby Blight chests within 1.5 m (3.27 change).
  Towers deal their skills' damage at the area level, show their attacks, and resolve lane counters, timed control
  and shocked ground. Cassia's Pride distinguishes damage sources.
  Once the defence ends, foundations and towers offer no more build or upgrade menu.
  Cast speed only shortens a cast: on the Glacial Cage, Stone Gaze, Freezebolt and minion Towers (client cooldowns)
  it touches only the cast-time floor; it shortens Lightning Storm's cast, not its cooldown, and leaves alone the
  Chilling and Seismic Towers (the server's own intervals). In the client (3.29.3d)
  Scout and Sentinel Towers kept their pace beside an Empowering Tower; the other towers and the anoints were not
  compared there.
  Docs: [Blight](../docs/game/blight.md).

- Simulacrum: five arenas and a 15-wave controller; opening and the wave-start prompt checked in the client.
  Per-type reward bars drive the native HUD via `AfflictionEndGameRules` (S→C 0x1f row 103 + S→C 0x2c9 mode 1; live
  HUD check pending), and waves pay all counted rewards at wave end
  ([protocol](../docs/protocol/21-hideouts.md#selected-encounter-inputs-simulacrum)).
  Arenas hide their waypoint, use measured spots, clear hostile leftovers and keep Lunacy's Watch off its ship.
  Starting a wave destroys every item on the ground, as the client warns.
  Its arenas use their encounter rules independently of the owner's Atlas preset.
  Scheduled bosses spawn before a scaled wave can award its rewards.
- Shared area corpse cleanup (`CorpseCleanup.cs`) sweeps every running area every 0.5 s: unusable corpses after
  2.5 s, usable (and unresolved-metadata) corpses after 12 s (no corpse is evicted mid-sink), and
  Simulacrum waves clear settled unusable corpses at wave boundaries. The 12 s tier was verified live in `1_1_2` on
  PoE 3.29.3d DX12; the 2.5 s tier and encounter guards are pending re-verification.
- Simulacrum waves apply their rolled hit and defence modifiers.
  Wave mods act when a monster effect is behind them (ailments, penetration, area, sap); the rest stay out.
  See [map hits](../docs/game/maps.md#monster-hit-modifiers).

- **Waypoint arrival.** Hideout entry uses the exact saved waypoint cell for spawn and movement origin,
  including login and returns from other areas.
  Live player and waypoint records used the same saved cell.

- Hideout editing moves and rotates installed furniture, the waypoint and NPCs through native C→S 0x5b.
  Selection, placements and Monster Statues persist per account/template; legacy homes migrate from the first
  character with a selected hideout (an explicit migration source can be configured). Cross-character client verification pending.
  Runtime interactions and path blockers follow the moved objects.
  Every template of the selected hideout is editable: one without a captured walk map leaves cell checks to the client.
  Furniture moves send 0x161 to rebuild native hideout model collision without changing object ids.
  Server blockers are registered again at saved positions on entry.
  NPCs and all functional furniture share inherited OT collision footprints and interaction clearance.
  Arrival correction runs after the full scene is registered; waypoints and ground loot remain passable.
  Live overlap escape and released-floor checks passed for all nine functional hideout objects.
  A player overlapping terrain or stationary objects is moved to a nearby clear cell after edits and during ticks.
  The map-device underfoot escape and walking through its released old position were verified in the client.
  Default devices use their template location or nearby clear floor if the waypoint blocks a portal or button.
  Extracted AO hull radii cover small and large map devices; persistence and clearance have automated coverage.
  Map-device, Nessa and stash movement/rotation and reconnect persistence were verified in the real client.
  The Decorations panel loads its list in the owner's hideout (0x21 own-hideout bit; it stayed on "Loading…" without it,
  live 2026-11-22). Placing (`C→S 0x59` by owned record, `0x5a` by hash), deleting (`0x5c` Delete key, `0x5d`) and
  resetting (`0x5e`) custom decorations, capped at 750, are saved per account; pets stand as ownerless pet objects.
  Stash, guild stash, waypoint and bench skins replace their stations until the last matching skin is removed.
  Entry, placement, removal, layout import (`0x0213`), and reset emit `S→C 0x0214` in-use decoration record updates.
  A placed map device variant replaces the working device, with its button from MapDevices.dat, a blocker that stops
  short of the button, and its model's own portal places or ring radius; the Puzzle Cube is refused.
  Hideout objects whose type has shared timers (the Djinn map devices, the Arcane and Kalguuran crafting benches) are
  sent with them, so placing one no longer ends the client with "Buffer Underflow" (#2031, live 2026-12-08).
  `/save_hideout` (command 50), league-scoped Item Display Case (`0x7b` `0x49`, `0x67`, `0x68`), Horticrafting
  Ctrl + click (`0xf9`), and `RecipeUnlockDisplay` area unlock flags are implemented (offline verified; live
  client checks pending).
  Hideout music box (`0x255`, saved and reported in `/save_hideout`, broadcast and replayed via `S→C 0x019e`
  `map_music_override`) is live client verified for track selection, default reset, and re-entry playback (visitor,
  guild hideout, and layout-import music checks pending).
  The dev `/statue` command places a saved stone Monster Statue of a chosen MonsterVarieties row (live client verified:
  no life bar or name, idle animation, survives leaving and re-entering).
  See [21](../docs/protocol/21-hideouts.md), Monster Statue and Moving installed furniture and NPCs.
- Ordinary crafting bench (2026-10-25, automated coverage; live client verification pending): all 765 active recipes
  and their 130 recipe flags are available.
  Exact modifiers, class masks, socket/link recipes, flask enchantments, replacement/removal and rare-affix rerolls
  are served.
  Payment combines main inventory and personal stash, including multiple tabs/currencies, and commits with the item
  atomically.
  Replacing an existing crafted mod (the Craft button relabelled "Replace", an ordinary request) costs only the
  recipe; with the multimod only the conflicting craft is replaced.
  Ctrl + click (C→S 0xe9) moves an inventory item onto the empty bench slot and the bench's item back.
  Tests cover each recipe/class, replacement with and without the multimod, and failed-payment/save cases.
  See [21](../docs/protocol/21-hideouts.md), Ordinary bench recipes and payment.
- Bench affordability correction: native bench counters exclude ordinary stash inventories.
  A separate, nonspendable currency-count view now publishes current personal stash totals on opening and refreshes
  after crafting, while actual main-inventory currency is counted once.
  Payment still uses only real items; large totals retain their full value.
  Automated checks pass; corrected live UI verification is pending.
  See [21](../docs/protocol/21-hideouts.md), Bench affordability.
- Helena placement and hideout picker entry point (2026-10-25, awaiting client confirmation): Helena stands
  screen-right of Niko and Select Hideout opens the native window.
  All exported personal templates are owned; selection, transfer and persistence are implemented.
  See [21](../docs/protocol/21-hideouts.md).
- Hideout picker crash fix (2026-10-25, awaiting client confirmation): initialize the campaign unlock bitset with S→C
  0x1f6 on area entry, before Helena can open the picker.
  Missing data caused the confirmed client access violation at 0x142174267.
  See [21](../docs/protocol/21-hideouts.md).
- **Niko and Kirac in the hideout (verified live, 2026-10-21):** Niko to Nessa's right, Kirac to her left.
  Faustus uses his native hideout NPC alongside them in every template, with the existing dialogue and saved editor placement.
  Kirac's hideout row has no dialogue of its own and uses the main Kirac's (`NpcCatalog.TalkSource`);
  Purchase Items sells maps. Kirac marks a conversation heard when chosen (NPCTalk column 15 league flags), which opens his next ones.
  His first Karui Shores conversation plays Introduction and offers Enter the Atlas and Take Map in sequence.
  The normal reward inventory grants one tier-one map per account league.
  Niko's Delve options need quest flag ThisIsMyHideout (sent in hideouts and the Mine Encampment) and league quest
  flag 68 DelveEncounterComplete (every character): NPCTalk columns 15-18 are league quest flag ids.
  See [21](../docs/protocol/21-hideouts.md).
- **Delve, first steps (verified live, 2026-10-21):** View Subterranean Chart opens the chart (S→C 0x7b kind 0x1c,
  from the client's screen table); its data request C→S 0x23f is answered with S→C 0x240, and one entry draws the
  first mine section (the other fields are being worked out with `/delve_chart`).
  Visit Mine Encampment goes to `Delve_Main` (with `Delve_Hub` as its embedded sub-area), which places its waypoint
  (drawn inactive: no 0x4c bit), `DelveMinerHub` Niko (`DelveOwner`, Act 4 `NpcClose`), stash, and guild stash;
  intro and reward Azurite trips are implemented (live-client verification pending).
  The World panel's special pins are all shown (league quest flags for every character, the Labyrinth's waypoint
  always activated). The Hideout, Menagerie, Mine Encampment, Forbidden Sanctum, Kingsmarch, Rogue Harbour and
  Monastery of the Keepers pins lead to their hubs, which have a clickable waypoint back, a stash, a guild stash
  (except the Menagerie, whose room has no guild stash) and their NPCs (Einhar, Divinia, the Kingsmarch villagers,
  the Heist crew, Ailith; Einhar also in every hideout).
  The hub waypoints stay unlit (client area-type rule).
  The upper hub entrance now reaches an initial Delve_Main mine section and its return gate leads back to the hub.
  Delve_Main emits the 0x1d return-area hash (flag byte 0 bit 0x08) and handles C→S 0x186 (Return to World).
  Owned hideouts emit 0x1d flag byte 1 bit 0x80 for hideout permissions.
  Native entry, ordinary walking and return were verified; see the initial terrain block below.
  Account checkpoint progression is implemented; physical terrain and encounter limitations are described below.
  See [16](../docs/protocol/16-waypoints.md) §4.
  See [21](../docs/protocol/21-hideouts.md).
- **The Sovereign (Allflame leagues):** after Valerie's introduction on the Deepwater Coast (`NPCTalk` 3932 sets league
  flag 1834 `DeepwaterBoatUnlocked`), its rowboat, the Deepwater World-panel pin and `/boat` reach The Sovereign.
  The hub is generated, with its waypoint, `Boat_AreaTransition_Animate` deck ↔ below-deck stairs (serialized with
  trailing `StateMachine` so `no_highlight` applies), deck and below-deck stashes and guild stashes, below-deck crafting
  bench, dynamic Valerie variants (789–794) on `ValeriePlacerOne/Two/Three` and below deck, `CorpseBattery` and
  `VesperCrafting` (795) ([08](../docs/protocol/08-area-transitions.md) §2, [16](../docs/protocol/16-waypoints.md) §4,
  [17](../docs/protocol/17-npcs.md)).
  Charts (rarity, affixes, level, room including Kishara's Rest `#29` at area level ≥ 81), the Chart Locker, Valerie's
  chart device and Voyage planner, and the deck's Bathysphere start Chart and Voyage runs whose grid, level and stats
  are the chart's or the board's, with the Maiden Voyage, Spirit Flame and Turning the Tide trackers (Quests 209–211,
  [03](../docs/protocol/03-area-and-world.md) §8, [05](../docs/protocol/05-inventories-and-ui.md) §3,
  [12](../docs/protocol/12-quests.md) §5, [13](../docs/protocol/13-items.md) §2).
  Guesses (G in the code): the chart inventories are per character while the tutorial's league flags are per account
  and league; the deck's map owner; the drop, room, implicit and border pools; when charts are consumed.
  Chart and border stats apply per cell on Charts and Voyages: pack size, Sulphur, experience, magic extra mods,
  combat affixes, Soul Eater, free lanterns, Strongboxes, Essence monoliths, Torment cages, Izaro altars, Treasure
  Anchors, minibosses, rare-monster drops and post-roll drop conversions.
  Voyage ground patches return in their chart cells after module reloads.
  Friendly Jellyfish spawn with chart packs but lack their special AI.
  Wildwood Wisps, Pantheon rare mods, rare fracture-on-death, wealthy barrel clusters and highly fishy remain open.
  The Active Voyage window (0x7b kind 0x72) and Bathysphere descent countdown (0x162) are wired (live check pending).
  A new instance of an encounter area (`/goto DeepwaterEncounter`, `/goto DeepwaterEncounterVoyage`) gets a random grid
  of the Sandy, Coral Forest and Coral Reef rooms (one room, or a 3 × 3 Voyage) with The Sovereign in it, sent in
  0x1d's extra data, and ruleset 171, which the client keeps (verified live, 3.29.3d, 2026-11-18;
  [03](../docs/protocol/03-area-and-world.md) §8).
  The player arrives in the bottom-left chart (cell 0's `default` point; the board's layout and orientation are from
  the client's code).
  Their level generation is in the [world status](world.md) ("Level generator port").
  The Chart and Voyage runs (lanterns placed where the client's snap puts them, server-side Auto-Lanterns via league
  flag 1841, drowning, the league's packs, Sulphur and its posed corpses, chests, collapse, capsules with a Voyage's
  entry capsule, the Bathysphere's staged descent, extraction to the deck's CollectionChest, Dredge) are in
  `Modules/Core/Content/Deepwater`, with its guesses marked G there ([03](../docs/protocol/03-area-and-world.md) §8,
  [12](../docs/protocol/12-quests.md) §5).
  Hazardous Depths' sea mines explode and barnacles bite (`DeepwaterTraps.cs`). In the client a mine's hit lowered
  the stepper's energy shield (life not read); earlier, one mine of four took no life, cause unknown.
  In co-op, a lantern dropped in darkness moves near a light when possible. Chat explains how to take control.
  Blessings of the Deep from the five Offerings and the Altar of the Deep
  ([league encounters](../docs/game/league-encounters.md)).
  Verified live (3.29.3d, 2026-11-19): a Chart's six lanterns, its collapse and ride up, a Voyage's Bathysphere called
  from a capsule and its three-stage descent, the haul on the deck and in the inventory on The Sovereign after a relog,
  the corpses without a GEAL error.
  Picked-up Dredge items carry the client's contraband item flag (header flags 0x0006,
  [13](../docs/protocol/13-items.md) §2), so they can be dragged (C→S 0x2a) or Ctrl+clicked (C→S 0x0112) into and out
  of a capsule's grid (inventory 113) and only there besides the main inventory; Send to Surface moves them, unmarked,
  to the deck's collection.
  Dredge flags persist in saves and cleanup covers offered items; Dredged gear stays out of auto-equip.
  A Voyage's start Bathysphere is sent `landed` 0 once one is called, so it stays unusable.
  Verified live 2026-11-19: the drag, the Ctrl+click both ways, the client refusing an unmarked item, Send to Surface
  from a cell capsule (the entry one refuses), the unlabelled start Bathysphere.
  An encounter area also gets ruleset 172, before 0x21, so the deck's Loot window (0x7b kind 0x6f) shows the
  collection; its Ctrl+click (C→S 0x0113) and Take All (ruleset 172 op 9) move it to the main inventory (verified live
  2026-11-19).
  What is still in a capsule's grid at a ride up goes, unmarked, to the collection or the inventory (G).
  Dead Man's Sulphur counts and pays across the Chart Locker, carried bags and personal stash.
  Vesper's Allflame Crafting (`0x7b` kind `0x69`, C→S `0x010f`, ruleset 172 op 2), all 11 crafting Ducats,
  Intangibility and the four `GhostflameCraftingOutput` display-case vats with hover mod-diff and relog persistence
  work ([03](../docs/protocol/03-area-and-world.md) §8, [05](../docs/protocol/05-inventories-and-ui.md) §3).
  Planned Voyage essence monoliths keep cell effects, wisp stats and Pantheon touch; Treasure Anchor and monster
  currency drops share the Stacked Deck conversion (not checked live).
  Treasure Clams can drop Rotmother's Mutiny alongside their gold, using an estimated container roll.
  Unspeakable Flesh drops a Ukatoa's Ducat (`DeepwaterLoot.cs`) and Consuming Phantasms burst
  (`DeepwaterMonsters.cs`, `EssenceDeathEffects.cs`). Seen live: the drop and the burst. Not checked live: a
  phantasm's chase, an attack on one, its burst's damage, and that the room's rares drop no Ducat.
  Cursed Ducats (inventories 115/116, C→S `0x0115`, area stats on Charts and Voyages, all six drops including Velka's
  `Ducat of Tsoatha's Gift` and Valerie's reclaimable "TAKE ALL" offer via C→S `0x008b`) and Messages in a Bottle
  (`0x0058` → `Cursor1` + `0x7b` kind `0x6d`) work ([05](../docs/protocol/05-inventories-and-ui.md) §3).
  Verified live 2026-11-19: Chaos and Changeling's Ducat crafts, vat crack/claim and relog reconstruction, Cursed
  Ducat socketing and reclaim, and Message in a Bottle reveal.
  Ship upgrades (`DeepwaterUpgrades` rows 0–4: `+1` lantern, Sulphur scaling, extra scattered objects, final-lantern
  Adrenaline, all five upgrade pieces with Vesper turn-ins `#3920–3924` unlocking copy-cap tiers and
  `GhostflameCraftingBenchProps_Stage1..6`), Act 1 Deepwater Fairgraves (`1_1_9` with dynamic `FlameBarrier1` and
  `AllFlameLanternDeepwater`, crediting minion/totem/trap/mine kills too), and Kishara's Rest (`#29` barrier → `#30` imbued level ≥ 83 boss arena with two-phase
  Cressie and Velka, guaranteed unique + 8% Coursing Current Support + first-kill quest drops, and
  `VelkaDescensionObject` opening Velka Bloodline `Descendancy#15`) work
  ([03](../docs/protocol/03-area-and-world.md) §8, [12](../docs/protocol/12-quests.md) §5,
  [17](../docs/protocol/17-npcs.md)).
  Verified live (3.29.3d, 2026-11-20): Sovereign stairs with no white hover glow, below-deck stashes and crafting
  bench, `LQF 1834` boat unlock, Ship Graveyard Fairgraves and Vesper awakening, all five upgrade turn-ins with
  `Stage2..6` props, Auto-Lanterns (`LQF 1841`) and final-lantern Adrenaline, Kishara's Rest `#29 → #30` with Cressie
  and Velka, Velka Bloodline (`Descendancy#15`) reload preserving Dredge loot and extraction, Vesper's revive scene,
  rotated charts, free-lantern cells, Strongboxes, Essence monoliths, Torment cages, Izaro altars, Treasure Anchors,
  and drop conversions (Stacked Decks, Gold, Corrupted).
  Presentation: objects are created first and their states sent as changes, so the client plays its own transitions
  (the deck's pipes, hatch and Bathysphere, the vats filled and emptied in place, chest open clips before the loot, the
  run Bathysphere's hatch, lantern packs and encounter guards emerging, Fairgraves' reveal and rising crew, Cressie's
  rise, Velka's dismount and enrage, and the per-player `Pointer` arrow via `PointerData`), and Valerie's, Vesper's,
  Fairgraves' and Velka's lines play from their triggers, the lantern callouts as client Functions (S→C 0x285,
  [17](../docs/protocol/17-npcs.md)). `OpenCurrentVoyage` (`0x7b` `0x72`) is gated off `DeepwaterHub` (prevents client
  crash at `0x140d8a900`), and party broadcasts/owner-leave continuations use `SendToAreaMembers` / `LiveAreaPlayer`.
  A change common to all goes to each member's own copy of an object (`DeepwaterLoot.SendAbout`; seen live with two
  clients on the clone vats, its other callers not checked on screen).
  Upgrade pieces wait until Vesper is awake (league flag 1859), as he takes no turn-in before.
  Verified live (3.29.3d, 2026-11-30, one client, sound off): the hub, a Chart and a Voyage, the three encounters,
  Fairgraves and Kishara's Rest; not seen: Cressie's pool leap, the party cases, Fairgraves' waves 2–3, "Keep
  Charting" and "Velka's Barrier", music and beams (sent only).
  Deferred crafting orbs: Resonator leftovers, Orb of Intention, Orb of Unravelling.
- **Allflame encounters in ordinary areas:** an Allflame character meets the Coral Nest, Cursed Treasure and Brinerot
  Plunder rooms the level generator places: their guards (golems and crabs, Drowned Crawlers, Brinerots), a chest that
  opens once they are dead for one Chart and ordinary chest loot, Ducats from Brinerot guards, and the opener's
  Craiceann's Call, Possession or Sailor's Lantern (`Modules/Core/Content/Deepwater`, `DeepwaterEncounters.cs`,
  `DeepwaterBuffs.cs`).
  Verified live 2026-11-19 in 1_2_1 and 1_1_4_1; a Standard character gets none.
  The trigger distance, guard counts, Ducat and buff chances are guesses in world.db (`deepwater_encounter_*`,
  `deepwater_*_chance`).
  Charts drop only from these chests ("The Sovereign" for their rolls).
  Possession can be cancelled by right-clicking its buff icon (`C→S 0x004b`, verified live 2026-11-20).
  Not built: Possession monster touches outside torment maps; the Drowned Crawlers' possessed rares; the Brinerot
  barrels' own monsters and `free` state (plain Brinerots stand in); dungeon areas such as The Submerged Passage, where
  the port rolls the room but does not place it.
- **Delve sulphite and the Crawler (verified live, 2026-10-29).**
  - The character's Voltaxic Sulphite is saved, sent on entering the Mine Encampment or a Delve area (S→C 0x228), and
    shown by the Subterranean Chart's gauge. `/sulphite <n>` sets it.
    Sulphite scarabs guarantee three shared, single-use map deposits with Niko. Natural encounters roll the area's
    composed Delve chance using the map's seed. Native area-level rewards scale with
    map quantity and the owner's legacy scarab bonus, cap at equipment capacity, and survive reentry/module reload.
    Fumes adds mine guards and a native enrage visual with +50% item quantity on affected monsters; its radius,
    guard placement and exact official combat tuning remain server approximations.
    Entry sends a full snapshot without a zero-gain event; chart opening refreshes its gauge with 0x226.
    Two updates for an unchanged saved balance settle the paused chart; its number follows the fill edge.
    A third update suppresses the native invalidation. Both the fill and label were verified without client changes.
  - The native HUD gauge is permanent in mine areas (type 27). Niko maps now keep its transient display visible
    with resource refreshes at the real saved balance, without gain popups. Native checks confirmed visibility
    across waiting and a deposit credit up to capacity. Wild Niko follows terrain height instead of a fixed Z.
    The encampment (type 15) still shows sulphite in its chart.
  - `/delve_crawler [x y degrees]` creates the stationary Crawler in the encampment or initial mine section,
    or moves and turns it.
    While parked it uses the native DelveMapViewer interaction type with the Crawler model and robot map icon,
    highlights on hover and opens the chart on a real mouse click. Moving carts use DelveRobot with native turning
    wheels; separate stationary chart pads carry the circular start/destination markers and original floor model.
    The mine entrance and opened pads remain usable on return trips, including after a reload.
    Repeated creation is idempotent; client/server blockers follow relocation and chart use checks walk-up range.
    Hub wheel meshes and the powered torch use the original body bones; explicit looping idle runs the engine.
    The user confirmed the engine animation after restarting the client.
  - The Voltaxic Generator console and its cables occupy their native hub-room positions.
    Walking up and clicking opens the native Delve upgrades tab with resources, upgrade prices and purchase buttons.
    Its shared window requires permanent achievement set 2 in AreaInstance; an empty list hides all its tabs.
    Azurite, upgrade levels and flare/dynamite counts persist per account/league with atomic costs, caps and rollback.
    Server transactions have automated coverage; live purchases remain unverified because the current balance is zero.
    Delve areas receive equipment stats and depths (`0x0228`). In-mine Flare/Dynamite throwing (`0x0190` /
    `0x022f`) is wired. Darkness stacks, life loss and recovery of light were checked live with generated rails.
    In lockstep, the Flare and Dynamite buttons also work as built-in `0x018e` skill presses.
    Live 3.29.3d checks cover a Flare suppressing Darkness until expiry and Dynamite opening a Fractured Wall.
    On a three-cell trip the same walk stopped before the wall, then passed through after detonation. A missed
    throw leaves the barrier intact. A broken wall stays open on re-entry to the same instance. Depth scaling,
    monster immunity and the loot behind the wall still need checks.
  - Delve chart routes now persist completed points/edges and the last successful checkpoint per account/league.
    The entrance layout is used only for the first trip; later edges connect two mine checkpoint rooms in the selected
    direction. Later trips generate fresh native Mines windows with new seeds, varied rooms and authored rail shapes;
    account history rejects repeated geometry/routes and prevents minimap reuse. Successful destinations expand
    chart blocks down and sideways. A complete neighbour halo preserves the native five-cell fog fade across block corners.
    Each confirmation reaches its selected node, then the Crawler parks.
    Intermediate corridor cells are part of that journey and never become separate checkpoint stops.
    Arrival starts three defence waves over five unpaused seconds, using the route's monster pool. Only after every
    wave has spawned and all destination defenders are dead does the point save and refresh the chart.
    Tunnel stragglers do not block completion; the next direction requires a new selection.
    Death, leaving or module reload discards the unfinished trip, retains spent sulphite and restores the saved point.
    The Crawler follows authored rails, waits at 70 cells (resumes below 60), and speeds up along the rails when led.
    Departure uses a `DelveRobotTrigger` ~30 cells ahead (enter within 10); in-place trips start immediately.
    Visit Encampment (0x017d) and route (0x0241) run off OnClientMessages; IS_NODE and PlayableSeed keep re-entry valid.
    Completion keeps a permanent endpoint light and plays the native checkpoint activation animation with its success sound.
    The Crawler's own forward axis leads each rail segment; rounded cells do not change its heading, and only clear
    sleeve connections are smoothed; each generated route stays on player-walkable cells. Lamps cover the exact start and finish.
    The added mine-side gate uses the hub model outside the Mine biome or the start cell, and when the start cell
    has no node or cannot be read.
    Wheels, engine, torch, checkpoint pads, 30-cell lamps and cables remain in place.
    Supported Weta/Spider packs
    scale with depth (up to 100 per authored pack); levels rise from 34 at depth 1 to 86 at depth 150, then stay 86.
    Kill rewards and 15–20 base completion items gain depth IIQ/IIR; the existing configurable item cap remains.
    Newly opened destinations receive one completion reward; revisiting opened points cannot farm free rewards.
    Native walking/Kinetic Blast completed a route with exact 24 sulphite debit and one reward. Native checks also
    confirmed cross-character checkpoint sharing and unfinished-trip death reset.
    DelveOwner enables chart continuity; Niko and Crawler center it on the last saved account checkpoint.
    Mine windows follow chart-cell origins so the underground position arrow follows the occupied checkpoint.
    Live Azurite shards (`0x0227`), trip cost (`0x022d`), completion ack (`0x022e`), full route `0x022c`, incremental
    `0x0240`, entry `0x015b`, Crawler `0x01b9`/`0x01bb` (`StopMovement`), and in-place multi-run routes are wired.
    Live checks of Crawler stops and in-place trips are pending.
    `DelveGeneration.cs` covers ten biomes, cross-biome seams, city chambers, boss sub-areas, obstructions, DarkChest
    corridors, drill shafts and outer sealing. Biomes 0–6 use depth weights. Rail extraction uses 426 rooms in
    `client.db`. The first mine matched the 3.29.3d client at seed 1. Two additional two-cell windows failed to
    generate in local checks. Biome-specific encounters and walled chest rewards remain partial.
  - The Crawler stands on the rails by the mine entrance at (408, 310), facing 90°, on every entry (placed live
    2026-10-30); the stash and the guild stash stand at hub.arm's own lines, (357, 294) and (347, 292).
  - `/stash_place` and `/guild_stash_place <x> <y> <degrees>` move the stash and the guild stash of any area until the
    player leaves it, to find their places.
  - See [21](../docs/protocol/21-hideouts.md) "Delve".
- **Hideout crafting bench placement (2026-10-25).** Personal hideout selection now handles the native 0x254 request,
  saves the selected WorldAreas Id per character and transfers immediately.
  Auth uses the saved choice on login; world-panel travel, `/hideout` and map return portals use the same home.
  Functional furniture and all four NPCs are placed on the selected template's floor.
  Selection decoding, persistence and placement have automated coverage;
  the new transfer and reconnect path awaits user verification in the client.
- The standard bench spawns to the left of the guild stash in hideouts, using the existing decoration's model and a
  walkable placement (placement confirmed in the real client).
  Clicking it now walks into interaction range and sends 0x7b kind 0x33, type 0 to open the ordinary crafting window.
  Automated checks cover the wire format; a live window-opening check is pending.
  Recipe unlocks and applying crafts are now implemented; see protocol/21-hideouts.md.

- A hideout claim area clears only after population finishes and all placed and held-back monsters are dead;
  `HideoutForest_Claim` spawns Nadia and Aidan, and claim areas without own packs inherit parent area packs so none
  auto-unlock on entry. Code: `Rules.HideoutClaim.cs`, `Monsters.Population.cs`, `MonsterPacks.cs`.

## Not working yet

- Hideouts: changing a placed decoration's appearance and the Puzzle Cube map device are not implemented
  ([21](../docs/protocol/21-hideouts.md)).
- Without a generated layout or walk-map capture, a map can place the player at an arbitrary cell.
  Such a map gets a random seed instead of seed 1, which is the seed captures are dumped at — pinning it there handed
  the client a layout it could not build and it exited (`MapWorldsColosseum`: "no suitable room found … cage_turn");
  the arena gates land next to their pair, not on the telepads;
  the portals look like player portals; the open map is lost on a Gateway restart
  ([21](../docs/protocol/21-hideouts.md) §5, "Open").
