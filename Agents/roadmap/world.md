# Roadmap: World, movement and the network

Part of the [Roadmap](../Roadmap.md); what already works in this area is in
[status/world.md](../status/world.md).
Items keep the Roadmap's priority groups, and are in rough priority order within each group.

## 1. Quality of life

### A server tick loop

- In live co-op, check same-ID replacements during join, item pickup after leaving and returning to range,
  and re-entry after daemon expiry in both network modes.
  Stagger three players’ first frames and check that expiring effects disappear for all three in either caster order.
  Check that a late entrant sees current life and buffs without a second create or a repeated animation.
  Show and hide a private object twice before the next frame and check that its replacement and peer copies survive.
  A replacement should inherit no life, stats or buffs from the previous object.
  Have a late joiner watch a summon update and disappear, then cancel a transfer with projectiles in flight.
  Confirm the player stays visible to peers and the old totem and its beams disappear.
  Check that a mercenary's ballistas disappear for both players when the owner leaves or the module reloads.
  On travel and reload, check that Desecrate, Slipstream, tethers, melee impacts and Winter Orb mortars disappear.
  Check predictive skill-bar restoration after a whole skill-list refresh and the maze return portal for bots.

- Continuous player recovery has its own 16 ms elapsed-game-time loop (regeneration, flasks and self RF);
  native ES regeneration, source removal and transfer/relog controls pass.
  Broader recovery and self RF visual verification remains separate.
  See Status and protocol/20-damage.md.
- Same-character concurrent/relog connections still need an explicit stat-publication owner and ordering contract.
  The closed/retired connection guard and its limits are in
  [character stat lifecycle](../docs/dev/character-stat-lifecycle.md).
- **Known:** `Program.TickRate` (30/s) only bounds attack times; hits use timers, the AI a 100 ms loop.
  Queue/lock/send timings and shared per-pass blocker indexes are implemented; there is no unified instance loop yet.
- **Done when:** one 30 Hz loop per instance drives movement estimates, AI and combat.

### Client-unprovable retail polish trigger tables

- **Known:** `scripts/re/polish_audit.py --fail-on-unclassified` classifies all 121 audio/VFX/animation/transition/dialogue tables in `data/client.db` against `Client/Game.exe` 3.29.3d.
  Six tables (`SoundEffects` remaining unscripted rows via `0x01c9`, `ItemPickupEffect`, `ItemClassPickupEffect`, `MicrotransactionAfkEffects`, `PortalAudio`, `PortalAudioEvents`) have no static client trigger mapping ([31](../docs/protocol/31-presentation-audio-and-polish.md) §4).
- **Start:** capture live retail S→C packets or audio/video traces for the six tables above and verify exact trigger conditions and cooldowns before wiring additional rows.
- **Done when:** verified retail triggers are wired and moved from `CLIENT-UNPROVABLE / SERVER-ONLY-TRIGGER` to `SERVER-DRIVEN: IMPLEMENTED` in `scripts/re/polish_audit.py`.

### Remaining client-message layouts

- **Known:** fixed 0x020a and 0x0059 messages retain every partial prefix using their primary client writers.
  Existing 0x0099 and chat-channel layouts remain unchanged.
- **Start:** establish each remaining unknown layout from its client writer before adding a fixed length.
  Do not infer a complete message size from a TCP read or attribute old disconnects without a trace.
- **Done when:** every supported client request remains framed across split and coalesced reads.

## 2. The world

### Server-side level generation

- **Known:** [status/world.md](../status/world.md) tracks the seed-1 traces and logged loads the generator matches.
  Missing height data includes animated hulls and the Lush Hideout waypoint. Both need resolved Z samples.
  The [extra room pool](../docs/re/011-level-generation.md#3b-extra-terrain-features-extraterrainfeaturescs)
  tracks Vaal entrances across floors, including rooms injected into mission tiles. The area stats cancel
  the entrance roll in campaign zones without a linked side area, including the Act 9 Belly of the Beast.
  `/tour <file>` with `live.ps1 -Walkmaps` records new (area, seed) loads; `levelgen tourlist` writes the lists.
- **Start:** the supported areas get random seeds, and a 5-seed tour of them found 4 loads the port gets wrong
  (1_2_15 at `0x14211bc2d`, 1_2_14_2 at `0x1420386d8`, [re/011](../docs/re/011-level-generation.md) §8 Random seeds)
  and 202 seeds it cannot generate (the Gateway plays a new instance at such a seed at a replacement seed it can,
  `ServerLevels.PlayableSeed`; fixing the generator errors gives those seeds back).
- **To be implemented with their leagues (out of scope for now):** the 202 areas whose level the client builds from
  data the server sends (`data/areas-unavailable.txt`). They come with each league's server side, not with the
  generator:
  - Delve (82): the mine cells and biomes (`Delve_*`); the client needs the server's cell data.
    Delve_Main now embeds the Hub sub-area, Azurite1_Q intro, DelveMinerMine and native mine nodes with captured movement.
    The initial Crawler has attached wheels, engine idle and a torch; the hub's native equipment console is placed.
    Equipment and completed chart points/edges persist per account/league; each trip saves one destination and parks
    for manual selection. Unfinished trips reset on interruption/death.
    Escort pacing, depth levels/packs/rewards, exact gradual
    sulphite debit, native walking/combat and the full chart inside the mine are implemented.
    Fresh server-generated Mines checkpoint windows replace the entrance layout after the first trip, with durable
    scene/route history and five-second final waves gating checkpoint saves.
    Intermediate corridor cells can now roll native dark rooms. Dynamite removes their Fractured Wall and
    its collision for the instance. The client also receives the transition and final damage state.
    Remaining: original biome populations, node-specific rewards, darkness resistance tuning, walled chests,
    restoring laid trails on reentry, shared sulphite migration and equipment cable visual tiers.
    Full `DelvePlugin` terrain generation (all 10 biomes, cross-biome seams, chamber/boss sub-areas, obstructions,
    DarkChest corridors, drill shafts, outer end-caps, and `FirstMineTerrain`) and 10-biome rail extraction are ported
    and checked on sampled 3.29.3d layouts.
  - Heist generates contracts, quests and multi-wing blueprints. Client 3.29.3d matched 27 regular,
    34 quest and 58 blueprint samples. Compare rare branch placement retries against additional layouts.
    Curio rolls now use 169 rewards weighted by 29,287 recorded offers in `world.db`. Job weights, guard
    density and escape jobs beyond lockpicking still need calibration. Two clients cleared the six finales.
    Compare boss priorities, phase thresholds and hazard footprints against reference encounters. See [Heist planning](../docs/protocol/21-hideouts.md#heist-planning-rogue-state-planningnpcs-and-alert-hud).
  - Synthesis (24): the memories (`Synthesis_Main*`, `Synthesis_Single*`).
  - The Temple of Atzoatl uses `IncursionTemplePlugin` and the saved plan's room hashes. Both
    [Alva and Chronicles](../docs/game/league-encounters.md) can open it. Real-client runs covered
    tier III rooms and re-entry through a shared hideout.
  - Sanctum (4): the floors (`SanctumCellar`, `SanctumCrypt`, `SanctumNave`, `SanctumVaults`); the client rebuilds
    the floor graph from the rooms the server sends.
  - Deepwater (2): generated on the server (status); left: run the gate on their seed-1 traces (the default grid; not
    possible on the host that ported them).
- The daily Labyrinth layout is step 1 of [The Labyrinth](#the-labyrinth).
- **Done when:** any seed gets its layout without a capture.

## 3. Gameplay

### The game's start and resurrection

- **Known:** items, equipment, the skill bar, experience and passives are saved per character in `data/characters.db`
  ([saves](../docs/saves.md)) ([13](../docs/protocol/13-items.md) §7, [11](../docs/protocol/11-skills.md) §11,
  [15](../docs/protocol/15-progression.md)), and every login starts at the last town's waypoint
  ([09](../docs/protocol/09-area-change.md) §4).
  This follows the real game on purpose: the area and position a character was in are not saved, because the real
  client never logs anyone into them.
  New characters start on The Twilight Strand and log in there until they enter a town;
  the ground weapon (with `auto_equip` on pickup), dying-exile/zombie skill-gem encounter, support chest, `C→S 0x020a`
  tutorial skip/completion flags, force walls 1/2/3, and Doorman are implemented.
  Hillock's death (quest a1q1) opens the gate into Lioneye's Watch ([12](../docs/protocol/12-quests.md) §6).
  The death screen's "Resurrect in Town" goes to the last town, with a loading screen, and is not offered before the
  character has one; "Resurrect at Checkpoint" goes next to the area's activated waypoint, else to the area's arrival
  point ([09](../docs/protocol/09-area-change.md) §7).
- **Done when** (low priority: the start and the gate work, these are visual): the Strand's gate plays its opening
  animation when Hillock dies ([12](../docs/protocol/12-quests.md) §6, "The gate's animation");
  "Resurrect at Checkpoint" goes to the last activated checkpoint of the area, with no loading screen.
  Waypoints are checkpoints, and the activated waypoint and intra-area boss-room entrance checkpoints are done;
  the separate `Metadata/MiscellaneousObjects/Checkpoint` objects are not placed yet, so "last activated" across
  standalone checkpoint objects is open.
  Dying in a map revives in the hideout / map device's area (done).
- Check mirrored transition highlights on both ends of a rotating map encounter with a late party arrival.
- **One-way entries:** the arrival next to the exit back needs an exit back.
  Lioneye's Watch from The Twilight Strand uses the town's named point `entrance1` (`AreaLayout.OneWayArrivals`,
  [08](../docs/protocol/08-area-transitions.md) §3): in the real game the player comes out on the town side of the
  gate.
  Other one-way links fall back to the area's spawn until their named entrance points are added.
  New one-way arrivals also need clearance from campaign chests, including where there is no return gate.
- Twilight's End still needs a two-client check with different plate flags and a rules reload before the second claim.

### The Viridian Wildwood (core 3.29)

- **Done:** core 3.29 Viridian Wildwood (`AzmeriPlugin` terrain generation, `AzmeriRules` `0x91` darkness/fuel/wisp protocol, T16+ Twisted Burrow spawns, one-way exit dispersal into `MapWisps`, core phenomena, native Wildwood uniques, `azmeri_*_wisps_found_+%` scaling, and `WildwoodEvents` / `BuyAzmeriItems` hooks for add-on mods; see [wildwood](../docs/game/wildwood.md)).
- **Remaining:** retail calibration of wisp trail density, fuel burn rate, and phenomenon spawn weights; optional add-on mod support for legacy 3.23 NPCs, wisp shops, and campaign intro tunnel.

### The Allflame (Deepwater) league

- **Known:** the client calls the 3.29 league Deepwater: league category 59 (LeagueCategoryToDisplayName), Rulesets
  171 DeepwaterRules and 172 DeepwaterHubRules, the hub DeepwaterHub "The Sovereign" (area type 53), the encounter
  areas DeepwaterEncounter and DeepwaterEncounterVoyage with the biomes DeepwaterSandy, CoralForest, CoralReef and
  ThermalVents (never shipped), and the `Deepwater*` tables.
  What works (including Charts, Voyages, Vesper crafting, Ducats, Cursed Ducats, Messages in a Bottle, Ship Upgrades,
  Quests 209–211, Act 1 Deepwater Fairgraves, Kishara's Rest Velka & Cressie, Velka Bloodline, and Auto-Lanterns) is in
  the [status](../status/hideouts-and-maps.md) ("The Sovereign").
  Ruleset 171 crashes the client where the DeepwaterPlugin is missing; it is sent only in the encounter areas
  ([03](../docs/protocol/03-area-and-world.md) §8).
  No packet capture of the league exists: the wiki (Curse of the Allflame, Voyage, Chart, Allflame crafting, Maiden
  Voyage) and the client's data and code are the sources.
- **Start** (remaining polish and follow-ups):
  1. Encounter levels: run the levelgen gate on the seed-1 traces of `DeepwaterEncounter` and `DeepwaterEncounterVoyage`
     ([server-side level generation](#server-side-level-generation)).
  2. Calibrate the Treasure Clam drop rate for Rotmother's Mutiny.
     Chart & Voyage polish: Friendly Jellyfish behaviour after spawning, the remaining chart stats
     (Pantheon rare mods, rare fracture-on-death, highly fishy),
     and account+league shared Chart
     Locker / charted storage (`Inventories.__col6` = 1) once an account-wide inventory store exists.
     Blessing altars left: live checks of the other stat effects, a stat after a reload,
     another player's Blessing on a party frame or name bar, and the orb change.
     Also left: calibrating their guessed spawn weights and placement.
     Not built: the combinations that also empower, and mercenaries' Blessings.
     Presentation left: dynamic placement weights for barnacle/sea-mine traps, shrines, and brine coral
     (server-only spawn weights), miniboss burrow states, rowboat animation, encounter chest open-clip loot waits,
     and live checks of Cressie's pool leap, lantern handoff on death and cleanup on reload.
  3. Deferred niche crafting orbs: Resonator leftovers.
  4. Global `NPCTalk` league-flag enforcement for the other 139 non-Deepwater NPCs (currently opt-in via
     `GameEvents.NpcUsesLeagueFlags` for NPCs 789–795).
  5. Brine King's Domain shrines: check the two placed shrines not yet clicked in the client. Their guard packs are
     not built: the encounter areas have no `MonsterPacks` row (room packs come from the room's biome), and which pack
     guards a shrine is unknown.
  5. Brine King's Domain shrines: the three placed shrines were seen in the client with the room forced; summoned
     creatures and entry from a chart are not checked. Their guard packs are not built: the encounter areas have no
     `MonsterPacks` row (room packs come from the room's biome), and which pack guards a shrine is unknown.
- **Done when:** an Allflame character plays the full league progression (Coast → The Sovereign → Charts & Voyages →
  Ship Upgrades → Fairgraves → Vesper Crafting → Kishara's Rest Velka & Cressie → Velka Bloodline) with live-client
  verification.

### Breaches

- Verify the full ground Hive defence and payout on Summit and Forbidden Woods after the stabiliser appears.
- Compare the Unstable Breach ring speed, enraged duration and loot spacing against 3.29 captures. The available 3.30
  captures cover payouts of 42–133 items, leaving smaller drops unverified.

### Unimplemented campaign league mechanics

- **Known:** campaign areas in Acts 1–10 now spawn Strongboxes (with Rogue Exiles), Essences, Voltaxic Sulphite,
  Act 2 Rituals (`1_2_8`, `1_2_13`) and Act 6–10 Smuggler's Caches, while four core league encounters that appear during
  the campaign have no campaign hook yet:
  - **Vaal Side Areas** (Acts 1–10 corruption side areas and Vaal Vessel bosses).
  - **Bestiary / Einhar** (Act 2+ campaign beast spawns, Einhar appearances and capture encounters).
  - **Blight / Cassia** (live-verified on 3.29.3d for maps/Blighted/Blight-ravaged; the 20 s build countdown and
    Blighted-map layout repair are in; HUD packets `0x0266`–`0x0269` and campaign live check pending).
  - **Delirium Mirrors** (Act 5+ campaign Delirium Mirror spawns and fog scaling).
- **Done when:** each league module is implemented and wired into campaign area generation at its retail act threshold.

### Vaal Vessels

- **Known:** strongboxes are done ([status](../status/world.md), "Strongboxes"). Vaal Vessels are strongboxes too
  (`VaalTempleChest`, `VaalEmpoweredChest`, `OrnateVaalBox*`): innately corrupted and rare, guarded by a Vaal side-area
  boss, and the Exquisite ones of Valdo's maps roll the Vaalsmithed prefixes, daemons that cast a Vaal skill
  (`ChestDaemonVaal*`: Spark, Flameblast, Firestorm, Caustic Arrow, Blade Vortex, Thrown Weapon, Volcanic Fissure).
- **Done:** Vaal Temple Map vessels and the Exquisite Vessel implicit are placed, and their Vaal side-area boss is
  summoned ([status](../status/hideouts-and-maps.md)).
- **Done:** the Vaalsmithed Firestorm, Caustic Arrow, Flameblast, Thrown Weapon, Spark and Volcanic Fissure daemons and
  the Of the Vaal suffix's Blade Vortex daemon act ([status](../status/world.md), "Strongboxes").
- **Start:** check their look and timing against the game's (`StrongboxDaemonSpells.cs`).
- **Done when:** the Vaalsmithed prefixes act as the client shows them.

### The Labyrinth

- **Known:** the server port generates the Labyrinth's rooms (249 of 257 match), and the gate baseline lists the
  supported ones ([re/011](../docs/re/011-level-generation.md), "Labyrinth pass").
  The day's layout is sent with each room in it. Normal and Cruel are playable from the plaza
  ([status](../status/world.md), "A Labyrinth run").
  The Aspirants' Plaza (`Labyrinth_Airlock`, `WaypointCatalog.LabyrinthPlaza`) is a waypoint the World panel's
  Labyrinth pin always shows.
  The Ascendancy Chamber's font chooses the ascendancy and gives the tier's two points, and Izaro's three trials are
  fought ([status](../status/world.md), "A Labyrinth run";
  [labyrinth-trials](../docs/game/labyrinth-trials.md), "Izaro's arenas").
  The tables are extracted (the `Labyrinth*` client tables): 4 tiers with their required trials, quest flag and area
  level, 18 trials, 47 sections, 223 section layout rows, 58 secrets and the Izaro chests.
  AreaTransition type 5 is Labyrinth ([08](../docs/protocol/08-area-transitions.md) §7), and
  `AreaTransitionCatalog` does not know the Labyrinth areas yet.
- **Known (trials):** the Gateway places each trial's door, `Switch_Once` levers, Locked Doors, plaque, portal,
  spike traps, the Imperial Gardens' dart traps, the Catacombs' roombas, the Chamber of Sins' sawblades with
  their toggling `Switch` levers and `Door_Open` cages, and the Crypt's spinners with its `Switch_Multi` and rail
  switches;
  The Lower Prison's trial completes with the real client ([status](../status/world.md), "Trials of Ascendancy").
  A trial is done for the client by its quest flag or its league quest flag; the plaque sets both, and the league
  flag is saved for the account's league, so every character of it has the trial
  ([labyrinth-trials](../docs/game/labyrinth-trials.md)).
- **Start**, one pull request per step, in this order:
  1. Izaro's own fight: his skills are in (`IzaroSkills.cs`; `LbBossShield`, in his row, was not seen in the original's
     fight, so it is left out). Left: his taunt, the Spikes' slow, the
     cooldowns against the original (ours; no `.ais`), and set-backs of his model after an order
     (`scripts/re/sync_report.py`, Game_TRACE=sync with `trace-sync.js`, measures them; the Shield Bash aimed at a cell is
     not live-checked).
     Normal's five arena mechanics are done (Toggle Statues, Gargoyles, Portals, Chrono Statues, Lieutenants:
     `Rules.IzaroArena.cs` places them and what they leave), and the Goddess of Justice. Ours, not the original's:
     the lieutenants' Storm Call is a skill of its own (the data casts it on an attack's hit), `bull_thorns` returns no
     damage (no values in the data), the circles' and their skills' radii, the Spirit Mortars' landing radius, and
     her Guardians' mortars, which the server throws (her `SummonSpecificMonstersFromMortars` action would pick its
     own landing spots, where the server places the guardians).
     Curse Fonts (Cruel/Merciless/Eternal) and their surviving return objects are implemented.
  2. Done: Izaro's chests in the last arena (LabyrinthIzaroChests at the IzaroChestMarkers), opened by Treasure Keys.
     Verify the loot distribution of directly placed Hidden Coffers and check keyed and puzzle rewards separately.
     Calibrate the base quantity and pools for chests without explicit reward mods, gem experience, map tiers
     and the exact distribution of the additional magic items.
  3. The Merciless Labyrinth (its select-window choice) and trials, then the secret rooms' objects (hidden doors, the Gauntlet, and the Payload room's cart `LabyrinthTrapKeyDelivery`, `pushed_by_player`, whose rail leads to the door: live, the user, it goes on while the player stands in its radius, goes back a little slower when they leave, and monsters seem to spawn round it) and darkshrines, the Divine Font (LabyrinthCraftOptions),
     enchantments, and remaining polish for the Eternal Labyrinth.
     Those two have Sentinel traps (wiki, 2.3.0): monsters (`Metadata/Monsters/Totems/LabyrinthPopUpTotem*`, type
     `LabyrinthMonsterTotem`: Endless Pain, Hazard, Drought, Sting, Unending Lethargy, Frost, Fire, Storm, Vaal Totem,
     some with Proximity Shield) that rise from the floor and debuff by an aura, sink when damaged and rise again
     (`ReviveAfterDuration`). The map trials' end rooms place them as points (`TrialsEndgame/*/end*.arm`), and
     MonsterGroupEntries' group 35 lists them; no Normal, Cruel or Merciless room has one. The Merciless and Eternal
     Labyrinths also have Argus (wiki), a boss in one room of the day's layout who drops a Treasure Key (done:
     `Rules.Argus.cs`).
- **Done when:** a character completes the six Normal trials, enters the day's Normal Labyrinth from the plaza,
  walks its rooms, defeats Izaro three times and chooses an ascendancy at the Altar, keeping it and its two points
  after a relog.

## 4. Server design

- **Predictive desync:** Shield Charge's first step and the map device walk need tracing. Two monsters can
  swap places when racing for one cell ([07](../docs/protocol/07-latency-visibility-movement.md) §5, "Open").
  Live checks on 3.29.3d still need to cover held Leap Slam after skipped startup and a rejected leap mid-walk.
  Observer traces are pending for long-range Groundbreaking and Whirling Blades on crossing targets beside walls.
- **Lockstep network mode:** the server decides every action and the client plays it back by server frames, each
  action start putting the client on the server's cell, which ends the parted copies of a crowd.
  It is the default way of playing (a client is served in it until it sends predictive messages); network parity is not verified
  ([status](../status/world.md)).
  - **Known:** M5's dormant-body membership and saved-cell restoration are accepted with open issues.
    The player's walk, attacks, spells, pick-ups and object uses, monsters' orders, hit recoveries, emerges and
    corpses, and other players' copies follow the client's frame rules, and world messages are explicit records in
    the client's key order ([07](../docs/protocol/07-latency-visibility-movement.md) §5, §6).
    On the 3.29.3b client held walks and pack fights (wand, bow, sword) stayed on the client's cells within GGG's
    margin, and single probes followed natural packs, a dense area, pick-ups, spells after a Move, a reconnect and
    two players.
    `PerfBench` covers dense area hits, stat refresh and lockstep request/frame response against retail figures;
    the reported Dunes stall near a strongbox still needs a matching trace.
    A 3.29.3d trace is pending for held Move Only past barrels, quest chests, strongboxes and Rhoa nests,
    through Goatmen and Dreadwheels, and during repeated default attacks.
    Check Move queued at contact on repeated forced bow and wand shots.
    Co-op cases include a stun or kill over a gap and leaving during a leap, charge or recovery.
    In a 3.29.3d Predictive replay the server landed Fetid Maw earlier when Chill expired in windup or flight.
    Live checks remain for 30% Hinder starting or expiring during a charge with a 75% movement bonus.
    A Lockstep observer should see Bear Trap stop a charge.
    On 3.29.3d, Void Sphere pulls during windup and flight interrupted Fetid Maw's leap before it hit.
    Live checks remain for a Shield Charge push, Chain Hook of Angling and Frostblink on the landing frame.
    Pending live checks cover a reload in flight and Chill or death during a Rhoa charge windup.
    Co-op traces are pending for a stun or kill between a late viewer's monster create and first movement replay.
    They include a blocked last step, a join, a runner change or the shooter leaving between a stun and TakeHit.
    Pending live reload checks include the first frame of a charge or leap and a stun waiting for projectile output.
    The original viewer and a late joiner both need a stop after a blocked step and a runner change.
    A live check remains for the view from the death screen after a monster leap or charge stops mid-action.
    Three-player checks after the target leaves include both join orders, a dead runner and retargeting at contact.
    Live checks are pending for a windup stun, a Predictive charge target with a Lockstep observer,
    charges interrupted by Vaal Cyclone and corpse removal inside Void Sphere.
    Left: the same measurements on 3.29.3c; steps that fall exactly on a frame's end (the client decides them with
    its float accumulator); two places where the generated walk grid is not the client's; the King in the Mists,
    which moves during its skills on the client; monsters' and minions' hits, still written at the frame's start;
    a held skill's repeat, one frame later than the client would take it; attack in place for a predictive client.
  - **Start:** measure on 3.29.3c. Then move the encounters and skills added since (Izaro's arena, Doedre's
    sewers, the Depraved Trinity, the Vaal Oversoul; Bladefall of Trarthus, Winter Orb, Storm Call, Discharge, Dark
    Bargain, Flicker Strike's effects) and the gm-commands mod to world records (`Game.SendWorldCreate`,
    `SendWorldRecord`, `SendWorldRemoval`): their own objects' messages still go out outside the frame's records.
    Then special action producers, sequence wrap, ranged chase behavior and the remaining skills and world
    interactions.
  - **Done when:** on a fixed bench every sync figure is within GGG's margin. The bench is pack fights per weapon,
    natural packs and a dense area. The figures are monsters standing per order kind, monsters in a pack, monsters
    walking per speed, the player standing and walking, and snap episodes.
    The server sends nothing the client ignores and frames its orders as GGG does.
    Skills, objects, area changes, bosses, two players and a real network link work as on GGG, or as the client plays
    them where GGG was never recorded.
    Turning it on by default stays the maintainer's decision.
- **HNC packets from the client** (type 0xDD): what the server should do with them
  ([07](../docs/protocol/07-latency-visibility-movement.md)).
- **Server-side world simulation** (monsters, combat): no project for it yet; add one when it is needed.
- **Several players** in one instance: player presence, poses, life, departure and body blockers are published.
  Verify two authenticated connections together, then add party admission to private instances and shared combat.
  Trade between players and party invite / accept / decline / leave work.
  Check kicks, disconnects and invitations across area transfers with two clients. Compare campaign downscaling
  against retail damage and reward curves ([28](../docs/protocol/28-player-trade.md) "Open").
  The native remote-player body and normal/unique monster clearance have single-client checks.
  See [status/world.md](../status/world.md) and [07](../docs/protocol/07-latency-visibility-movement.md).
